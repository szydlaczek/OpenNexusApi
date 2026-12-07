using FluentValidation;
using Wolverine;
using OpenNexus.Platform.Core.Contracts;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using OpenNexus.Modules.Customers.Contracts;
using OpenNexus.Modules.Customers.Features.CreateCustomer;
using OpenNexus.Modules.Customers.Features.GetCustomers;
using OpenNexus.Modules.Customers.Permissions;
using OpenNexus.Platform.Application;
using OpenNexusApi.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using OpenNexus.Modules.Metadata.Contracts;
using OpenNexus.Modules.Metadata.Permissions;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Customers.Domain;
using OpenNexus.Modules.Customers.Persistence;
using OpenNexus.Platform.Core.Events;

namespace OpenNexusApi.Tests.Integration;

public sealed class WolverinePipelineTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    [Fact]
    public async Task Direct_invocation_validates_input_before_a_handler_can_write()
    {
        var tenant = Guid.NewGuid();
        using var token = fixture.Client(tenant);
        await InAuthenticatedScope(token, async bus =>
        {
            var failure = await Assert.ThrowsAsync<ValidationException>(() => bus.InvokeAsync<CustomerResponse>(new CreateCustomerCommand(new CustomerInput(""))));
            Assert.Contains(failure.Errors, error => error.PropertyName == "Name");
        });
        await using var db = fixture.DbContext(tenant);
        Assert.Empty(db.Customers);
    }

    [Fact]
    public async Task Direct_invocation_requires_current_database_permissions()
    {
        using var token = fixture.Client(Guid.NewGuid(), [CustomerPermissions.Read]);
        await InAuthenticatedScope(token, async bus =>
            await Assert.ThrowsAsync<RequestAccessDeniedException>(() => bus.InvokeAsync<CustomerResponse>(new CreateCustomerCommand(new CustomerInput("")))));
    }

    [Fact]
    public async Task Direct_query_invocation_validates_pagination()
    {
        using var token = fixture.Client(Guid.NewGuid(), [CustomerPermissions.Read]);
        await InAuthenticatedScope(token, async bus =>
        {
            var failure = await Assert.ThrowsAsync<ValidationException>(() => bus.InvokeAsync<PagedResult<CustomerResponse>>(new ListCustomersQuery(0, 101)));
            Assert.Contains(failure.Errors, error => error.PropertyName == "Page");
            Assert.Contains(failure.Errors, error => error.PropertyName == "PageSize");
        });
    }

    [Fact]
    public async Task Direct_invocation_rejects_missing_identity_and_bus_instances_are_scoped()
    {
        using var first = fixture.Factory.Services.CreateScope();
        using var second = fixture.Factory.Services.CreateScope();
        var accessor = first.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
        var previous = accessor.HttpContext;
        accessor.HttpContext = null;
        try
        {
            var bus = first.ServiceProvider.GetRequiredService<IMessageBus>();
            Assert.Same(bus, first.ServiceProvider.GetRequiredService<IMessageBus>());
            Assert.NotSame(bus, second.ServiceProvider.GetRequiredService<IMessageBus>());
            await Assert.ThrowsAsync<AuthenticationRequiredException>(() => bus.InvokeAsync<PagedResult<CustomerResponse>>(new ListCustomersQuery(0, 101)));
        }
        finally { accessor.HttpContext = previous; }
    }

    [Fact]
    public async Task Direct_invocation_cannot_bypass_custom_field_validation()
    {
        var tenant = Guid.NewGuid();
        using var token = fixture.Client(tenant, CustomerPermissions.All.Concat(MetadataPermissions.All));
        var created = await token.PostAsJsonAsync("/api/custom-field-definitions",
            new CreateFieldInput("customers.customer", "required_number", "Integer", new("Number", Required: true)));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var input = JsonDocument.Parse("{\"required_number\":\"invalid\"}");
        await InAuthenticatedScope(token, async bus =>
        {
            var failure = await Assert.ThrowsAsync<ValidationException>(() => bus.InvokeAsync<CustomerResponse>(
                new CreateCustomerCommand(new CustomerInput("Invalid direct write", CustomFields: input.RootElement))));
            Assert.Contains(failure.Errors, error => error.PropertyName == "CustomFields.required_number");
        });
        await using var db = fixture.DbContext(tenant);
        Assert.Empty(db.Customers);
    }

    [Fact]
    public async Task Async_validators_run_sequentially_in_the_same_scope_as_handler_persistence_and_events()
    {
        var tenant = Guid.NewGuid();
        var observations = new ValidationObservations();
        await using var factory = fixture.Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddScoped<ValidationTrace>();
            services.AddSingleton(observations);
            services.AddScoped<IValidator<CreateCustomerCommand>, FirstAsyncValidator>();
            services.AddScoped<IValidator<CreateCustomerCommand>, SecondAsyncValidator>();
            services.AddScoped<IEventHandler<CustomerCreatedEvent>, ValidationObserver>();
        }));
        using var token = fixture.Client(tenant);
        CustomerResponse? response = null;
        await InAuthenticatedScope(token, async bus => response = await bus.InvokeAsync<CustomerResponse>(
            new CreateCustomerCommand(new CustomerInput("Scoped Wolverine write"))), factory);
        Assert.NotNull(response);
        Assert.Equal(new[] { 1, 2, 3 }, observations.Steps);
        Assert.Single(observations.ContextIds.Distinct());
        Assert.True(observations.HandlerEntityWasTracked);
    }

    [Fact]
    public async Task Failure_after_commit_does_not_implicitly_retry_the_customer_write()
    {
        var tenant = Guid.NewGuid();
        await using var factory = fixture.Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddScoped<IEventHandler<CustomerCreatedEvent>, FailingSubscriber>()));
        using var token = fixture.Client(tenant);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = token.DefaultRequestHeaders.Authorization;
        var response = await client.PostAsJsonAsync("/api/customers", new CustomerInput("Committed once"));
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        await using var db = fixture.DbContext(tenant);
        Assert.Single(await db.Customers.ToArrayAsync());
    }

    public sealed class ValidationTrace
    {
        public List<int> Steps { get; } = [];
        public List<Guid> ContextIds { get; } = [];
    }
    public sealed class ValidationObservations
    {
        public int[] Steps { get; set; } = [];
        public Guid[] ContextIds { get; set; } = [];
        public bool HandlerEntityWasTracked { get; set; }
    }
    public sealed class FirstAsyncValidator : AbstractValidator<CreateCustomerCommand>
    {
        public FirstAsyncValidator(ValidationTrace trace, CustomersDbContext db) => RuleFor(message => message).CustomAsync(async (_, _, ct) =>
        {
            await Task.Yield();
            ct.ThrowIfCancellationRequested();
            Assert.Empty(trace.Steps);
            trace.ContextIds.Add(db.ContextId.InstanceId);
            trace.Steps.Add(1);
        });
    }
    public sealed class SecondAsyncValidator : AbstractValidator<CreateCustomerCommand>
    {
        public SecondAsyncValidator(ValidationTrace trace, CustomersDbContext db) => RuleFor(message => message).CustomAsync(async (_, _, ct) =>
        {
            await Task.Yield();
            ct.ThrowIfCancellationRequested();
            Assert.Equal(new[] { 1 }, trace.Steps);
            trace.ContextIds.Add(db.ContextId.InstanceId);
            trace.Steps.Add(2);
        });
    }
    public sealed class ValidationObserver(ValidationTrace trace, CustomersDbContext db, ValidationObservations observations)
        : IEventHandler<CustomerCreatedEvent>
    {
        public Task HandleAsync(CustomerCreatedEvent message, CancellationToken cancellationToken)
        {
            trace.Steps.Add(3);
            trace.ContextIds.Add(db.ContextId.InstanceId);
            observations.Steps = trace.Steps.ToArray();
            observations.ContextIds = trace.ContextIds.ToArray();
            observations.HandlerEntityWasTracked = db.ChangeTracker.Entries<Customer>().Any(entry => entry.Entity.Id == message.CustomerId);
            return Task.CompletedTask;
        }
    }
    public sealed class FailingSubscriber : IEventHandler<CustomerCreatedEvent>
    {
        public Task HandleAsync(CustomerCreatedEvent message, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Simulated post-commit subscriber failure.");
    }

    private async Task InAuthenticatedScope(HttpClient token, Func<IMessageBus, Task> action, WebApplicationFactory<Program>? factory = null)
    {
        using var scope = (factory ?? fixture.Factory).Services.CreateScope();
        var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
        var previous = accessor.HttpContext;
        var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        context.Request.Headers.Authorization = token.DefaultRequestHeaders.Authorization!.ToString();
        accessor.HttpContext = context;
        try
        {
            var result = await context.AuthenticateAsync("Bearer");
            Assert.True(result.Succeeded);
            context.User = result.Principal!;
            await action(scope.ServiceProvider.GetRequiredService<IMessageBus>());
        }
        finally { accessor.HttpContext = previous; }
    }
}
