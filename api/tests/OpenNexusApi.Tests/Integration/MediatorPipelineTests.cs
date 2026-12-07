using FluentValidation;
using Mediator;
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

namespace OpenNexusApi.Tests.Integration;

public sealed class MediatorPipelineTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    [Fact]
    public async Task Direct_send_validates_input_before_a_handler_can_write()
    {
        var tenant = Guid.NewGuid();
        using var token = fixture.Client(tenant);
        await InAuthenticatedScope(token, async sender =>
        {
            var failure = await Assert.ThrowsAsync<ValidationException>(() => sender.Send(new CreateCustomerCommand(new CustomerInput(""))).AsTask());
            Assert.Contains(failure.Errors, error => error.PropertyName == "Name");
        });
        await using var db = fixture.DbContext(tenant);
        Assert.Empty(db.Customers);
    }

    [Fact]
    public async Task Direct_send_requires_current_database_permissions()
    {
        using var token = fixture.Client(Guid.NewGuid(), [CustomerPermissions.Read]);
        await InAuthenticatedScope(token, async sender =>
            await Assert.ThrowsAsync<RequestAccessDeniedException>(() => sender.Send(new CreateCustomerCommand(new CustomerInput("Denied"))).AsTask()));
    }

    [Fact]
    public async Task Direct_query_send_validates_pagination()
    {
        using var token = fixture.Client(Guid.NewGuid(), [CustomerPermissions.Read]);
        await InAuthenticatedScope(token, async sender =>
        {
            var failure = await Assert.ThrowsAsync<ValidationException>(() => sender.Send(new ListCustomersQuery(0, 101)).AsTask());
            Assert.Contains(failure.Errors, error => error.PropertyName == "Page");
            Assert.Contains(failure.Errors, error => error.PropertyName == "PageSize");
        });
    }

    [Fact]
    public async Task Direct_send_rejects_missing_identity_and_mediator_instances_are_scoped()
    {
        using var first = fixture.Factory.Services.CreateScope();
        using var second = fixture.Factory.Services.CreateScope();
        var accessor = first.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
        var previous = accessor.HttpContext;
        accessor.HttpContext = null;
        try
        {
            var sender = first.ServiceProvider.GetRequiredService<ISender>();
            Assert.Same(sender, first.ServiceProvider.GetRequiredService<ISender>());
            Assert.NotSame(sender, second.ServiceProvider.GetRequiredService<ISender>());
            await Assert.ThrowsAsync<AuthenticationRequiredException>(() => sender.Send(new ListCustomersQuery()).AsTask());
        }
        finally { accessor.HttpContext = previous; }
    }

    [Fact]
    public async Task Direct_send_cannot_bypass_custom_field_validation()
    {
        var tenant = Guid.NewGuid();
        using var token = fixture.Client(tenant, CustomerPermissions.All.Concat(MetadataPermissions.All));
        var created = await token.PostAsJsonAsync("/api/custom-field-definitions",
            new CreateFieldInput("customers.customer", "required_number", "Integer", new("Number", Required: true)));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var input = JsonDocument.Parse("{\"required_number\":\"invalid\"}");
        await InAuthenticatedScope(token, async sender =>
        {
            var failure = await Assert.ThrowsAsync<ValidationException>(() => sender.Send(
                new CreateCustomerCommand(new CustomerInput("Invalid direct write", CustomFields: input.RootElement))).AsTask());
            Assert.Contains(failure.Errors, error => error.PropertyName == "CustomFields.required_number");
        });
        await using var db = fixture.DbContext(tenant);
        Assert.Empty(db.Customers);
    }

    private async Task InAuthenticatedScope(HttpClient token, Func<ISender, Task> action)
    {
        using var scope = fixture.Factory.Services.CreateScope();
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
            await action(scope.ServiceProvider.GetRequiredService<ISender>());
        }
        finally { accessor.HttpContext = previous; }
    }
}
