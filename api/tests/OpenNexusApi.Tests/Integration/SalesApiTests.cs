using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using FluentValidation;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using OpenNexus.Modules.Customers.Contracts;
using OpenNexus.Modules.Customers.Permissions;
using OpenNexus.Modules.Metadata.Contracts;
using OpenNexus.Modules.Metadata.Permissions;
using OpenNexus.Modules.Sales.Contracts;
using OpenNexus.Modules.Sales.Domain;
using OpenNexus.Modules.Sales.Features.Documents;
using OpenNexus.Modules.Sales.Features.Opportunities;
using OpenNexus.Modules.Sales.Features.Pipelines;
using OpenNexus.Modules.Sales.Permissions;
using OpenNexus.Modules.Sales.Persistence;
using OpenNexus.Modules.Sales.Services;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Contracts;
using OpenNexus.Platform.Persistence;
using OpenNexusApi.Tests.Infrastructure;
using Wolverine;

namespace OpenNexusApi.Tests.Integration;

public sealed class SalesApiTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    private static IEnumerable<string> All => SalesPermissions.All.Concat(CustomerPermissions.All).Concat(MetadataPermissions.All);
    private static DocumentInput Document(Guid customer, Guid? opportunity = null, JsonElement? fields = null) =>
        new("Implementation", customer, "PLN", [new("Consulting", 2, 100, 12.5m, 23), new("Setup", 1, 0.005m)],
            opportunity, CustomFields: fields);
    private static OpportunityInput OpportunityValues(PipelineResponse pipeline, Guid? customer = null, JsonElement? fields = null) =>
        new("CRM rollout", pipeline.Id, pipeline.Stages[0].Id, 5000, "PLN", customer, ExpectedCloseOn: new DateOnly(2027, 1, 31), CustomFields: fields);
    private static PipelineInput PipelineValues(PipelineResponse pipeline, bool active = true) => new(pipeline.Name,
        pipeline.Stages.Select(s => new StageInput(s.Name, s.Probability, s.IsActive, s.Id)).ToArray(), active);

    [Fact]
    public async Task Discovery_metadata_openapi_and_readiness_include_sales()
    {
        using var client = fixture.Client(Guid.NewGuid(), All);
        Assert.Contains("sales", await client.GetStringAsync("/api/modules"));
        foreach (var type in new[] { "sales.opportunity", "sales.quote", "sales.order" })
            Assert.Equal(type, (await client.GetFromJsonAsync<EntityMetadataResponse>("/api/metadata/entities/" + type))!.EntityType);
        var openapi = await client.GetStringAsync("/openapi/v1.json");
        Assert.Contains("/api/sales/quotes/{id}/convert", openapi);
        using var description = JsonDocument.Parse(openapi);
        var responseSchema = description.RootElement.GetProperty("paths").GetProperty("/api/sales/quotes")
            .GetProperty("post").GetProperty("responses").GetProperty("201").GetProperty("content").GetProperty("application/json").GetProperty("schema");
        Assert.Contains("DocumentResponse", responseSchema.GetRawText());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready")).StatusCode);
    }
    [Fact]
    public async Task Pipelines_edit_stages_with_versions_and_archive_without_rewriting_opportunities()
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant, All);
        var pipeline = await CreatePipeline(client);
        var opportunity = await CreateOpportunity(client, OpportunityValues(pipeline));
        var input = PipelineValues(pipeline) with { Stages = pipeline.Stages.Select((s, i) => new StageInput(s.Name, i == 0 ? 80 : s.Probability, true, s.Id)).ToArray() };
        input = input with { Stages = [.. input.Stages, new StageInput("Closing", 90)] };
        var updated = await Read<PipelineResponse>(await client.PutAsJsonAsync($"/api/sales/pipelines/{pipeline.Id}", new UpdatePipelineInput(1, input)), HttpStatusCode.OK);
        Assert.Equal(2, updated.Version);
        Assert.Equal(3, updated.Stages.Count);
        input = PipelineValues(updated); // Subsequent edits retain the newly returned stage ID.
        await using (var evidence = fixture.OperationsContext())
        {
            var addedStage = updated.Stages.Single(stage => stage.Name == "Closing");
            Assert.Equal("Created", (await evidence.Audit.SingleAsync(entry => entry.EntityId == addedStage.Id)).Operation);
        }
        Assert.Equal(10, (await client.GetFromJsonAsync<OpportunityResponse>($"/api/sales/opportunities/{opportunity.Id}"))!.Probability);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"/api/sales/pipelines/{pipeline.Id}", new UpdatePipelineInput(1, input))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"/api/sales/pipelines/{pipeline.Id}", new UpdatePipelineInput(2,
            input with { Stages = input.Stages.Take(1).ToArray() }))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"/api/sales/pipelines/{pipeline.Id}?expectedVersion=2")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/api/sales/pipelines/{pipeline.Id}",
            new UpdatePipelineInput(2, input with { IsActive = false }))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/sales/opportunities", OpportunityValues(pipeline))).StatusCode);
        var won = await Read<OpportunityResponse>(await client.PostAsJsonAsync($"/api/sales/opportunities/{opportunity.Id}/status", new StatusInput(1, "Won")), HttpStatusCode.OK);
        Assert.Equal(100, won.Probability);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync($"/api/sales/opportunities/{opportunity.Id}/status", new StatusInput(2, "Open"))).StatusCode);
    }
    [Fact]
    public void Opportunity_status_command_formats_as_its_type_name()
    {
        var command = new OpportunityStatusCommand(Guid.NewGuid(), new StatusInput(2, "Lost", "Competitor"));
        Assert.Equal(nameof(OpportunityStatusCommand), command.ToString());
    }

    [Fact]
    public async Task Opportunity_lifecycle_filters_and_stale_writes_are_enforced()
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant, All);
        var pipeline = await CreatePipeline(client);
        var input = OpportunityValues(pipeline);
        var opportunity = await CreateOpportunity(client, input);
        var moved = await Read<OpportunityResponse>(await client.PutAsJsonAsync($"/api/sales/opportunities/{opportunity.Id}",
            new UpdateOpportunityInput(1, input with { StageId = pipeline.Stages[1].Id })), HttpStatusCode.OK);
        Assert.Equal(70, moved.Probability);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"/api/sales/opportunities/{opportunity.Id}", new UpdateOpportunityInput(1, input))).StatusCode);
        var path = $"/api/sales/opportunities/{opportunity.Id}";
        var status = path + "/status";
        var loss = new StatusInput(2, "Lost", "Competitor");
        using var anonymous = fixture.Factory.CreateClient();
        using var reader = fixture.Client(tenant, [SalesPermissions.OpportunitiesRead]);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(status, loss)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(status, loss)).StatusCode);
        foreach (var reason in new[] { null, " ", new string('x', 1001) })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(status, loss with { Reason = reason })).StatusCode);
        var lost = await Read<OpportunityResponse>(await client.PostAsJsonAsync(status, loss), HttpStatusCode.OK);
        Assert.Equal(("Lost", 3L, loss.Reason), (lost.Status, lost.Version, lost.LostReason));
        var stored = await Read<OpportunityResponse>(await reader.GetAsync(path), HttpStatusCode.OK);
        Assert.Equal(loss.Reason, stored.LostReason);
        Assert.NotNull(lost.ClosedAt);
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"/api/sales/opportunities/{opportunity.Id}?expectedVersion=3")).StatusCode);
        var reopened = await Read<OpportunityResponse>(await client.PostAsJsonAsync($"/api/sales/opportunities/{opportunity.Id}/status", new StatusInput(3, "Open")), HttpStatusCode.OK);
        Assert.Equal(70, reopened.Probability);
        Assert.Null(reopened.LostReason);
        var page = (await client.GetFromJsonAsync<PagedResult<OpportunityResponse>>($"/api/sales/opportunities?pipelineId={pipeline.Id}&stageId={pipeline.Stages[1].Id}&status=Open&currency=pln&search=rollout"))!;
        Assert.Single(page.Items);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/sales/opportunities/{opportunity.Id}?expectedVersion=4")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/sales/pipelines/{pipeline.Id}?expectedVersion=1")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/sales/pipelines/{pipeline.Id}")).StatusCode);
    }
    [Theory]
    [InlineData("quotes", "Sent")]
    [InlineData("orders", "Confirmed")]
    public async Task Documents_calculate_totals_number_edit_and_lock_after_transition(string resource, string status)
    {
        using var client = fixture.Client(Guid.NewGuid(), All);
        var customer = await CreateCustomer(client);
        var input = Document(customer);
        var document = await CreateDocument(client, resource, input);
        Assert.EndsWith("-000001", document.Number);
        Assert.Equal(175.01m, document.NetTotal);
        Assert.Equal(40.25m, document.TaxTotal);
        Assert.Equal(215.26m, document.GrossTotal);
        Assert.Equal(0.01m, document.Lines[1].NetAmount);
        var update = await Read<DocumentResponse>(await client.PutAsJsonAsync($"/api/sales/{resource}/{document.Id}",
            new UpdateDocumentInput(1, input with { Title = "Revised" })), HttpStatusCode.OK);
        Assert.Equal(document.Number, update.Number);
        Assert.Equal(2, update.Version);
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"/api/sales/{resource}/{document.Id}?expectedVersion=1")).StatusCode);
        var transitioned = await Read<DocumentResponse>(await client.PostAsJsonAsync($"/api/sales/{resource}/{document.Id}/status", new StatusInput(2, status)), HttpStatusCode.OK);
        Assert.Equal(status, transitioned.Status);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"/api/sales/{resource}/{document.Id}", new UpdateDocumentInput(3, input))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"/api/sales/{resource}/{document.Id}?expectedVersion=3")).StatusCode);
        Assert.Single((await client.GetFromJsonAsync<PagedResult<DocumentResponse>>($"/api/sales/{resource}?status={status}&customerId={customer}&search=Revised"))!.Items);
        var draft = await CreateDocument(client, resource, input);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/sales/{resource}/{draft.Id}?expectedVersion=1")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"/api/customers/{customer}?expectedVersion=1")).StatusCode);
    }
    [Fact]
    public async Task Concurrent_quote_conversion_is_idempotent_and_atomically_audited()
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant, All);
        var customer = await CreateCustomer(client);
        var quote = await AcceptedQuote(client, customer);
        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => client.PostAsJsonAsync($"/api/sales/quotes/{quote.Id}/convert", new ConvertQuoteInput(quote.Version))));
        var orders = new List<DocumentResponse>();
        foreach (var response in responses) orders.Add(await Read<DocumentResponse>(response, HttpStatusCode.OK));
        Assert.Single(orders.Select(o => o.Id).Distinct());
        var order = orders[0];
        Assert.Equal(quote.Id, order.SourceQuoteId);
        Assert.Equal(quote.GrossTotal, order.GrossTotal);
        Assert.EndsWith("-000001", order.Number);
        var converted = (await client.GetFromJsonAsync<DocumentResponse>($"/api/sales/quotes/{quote.Id}"))!;
        Assert.Equal("Converted", converted.Status);
        Assert.Equal(order.Id, converted.ConvertedOrderId);
        Assert.Equal(quote.Version + 1, converted.Version);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync($"/api/sales/quotes/{quote.Id}/convert", new ConvertQuoteInput(1))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"/api/sales/orders/{order.Id}?expectedVersion=1")).StatusCode);
        await using var db = fixture.SalesContext(tenant);
        Assert.Equal(1, await db.Orders.CountAsync(o => o.SourceQuoteId == quote.Id));
        await using var operations = fixture.OperationsContext();
        var evidence = await operations.Audit.Where(e => e.EntityId == order.Id).SingleAsync();
        var related = await operations.Audit.Where(e => e.EntityId == quote.Id && e.CorrelationId == evidence.CorrelationId).ToArrayAsync();
        Assert.Single(related);
        var auditIds = related.Select(e => e.Id).Append(evidence.Id).ToArray();
        Assert.Equal(2, await operations.Outbox.CountAsync(e => auditIds.Contains(e.EventId)));
        db.Orders.Add(Order.Create(tenant, "SO-duplicate", "Duplicate", customer, null, "PLN", [new("A", 1, 1)], null, quote.Id));
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal("23505", Assert.IsType<PostgresException>(error.InnerException).SqlState);
    }
    [Fact]
    public async Task Failed_conversion_preserves_quote_number_and_audit_and_can_be_retried_after_schema_fix()
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant, All);
        var customer = await CreateCustomer(client);
        var quote = await AcceptedQuote(client, customer);
        await Define(client, "sales.order", "purchase_reference", required: true);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync($"/api/sales/quotes/{quote.Id}/convert", new ConvertQuoteInput(3))).StatusCode);
        await using var db = fixture.SalesContext(tenant);
        Assert.Empty(await db.Orders.ToArrayAsync());
        Assert.Equal("Accepted", (await db.Quotes.AsNoTracking().SingleAsync(q => q.Id == quote.Id)).Status);
        using var json = JsonDocument.Parse("{\"purchase_reference\":\"PO-123\"}");
        var order = await Read<DocumentResponse>(await client.PostAsJsonAsync($"/api/sales/quotes/{quote.Id}/convert", new ConvertQuoteInput(3, json.RootElement)), HttpStatusCode.OK);
        Assert.EndsWith("-000001", order.Number);
        Assert.Equal("PO-123", order.CustomFields.GetProperty("purchase_reference").GetString());
    }
    [Theory]
    [InlineData("pipelines")]
    [InlineData("opportunities")]
    [InlineData("quotes")]
    [InlineData("orders")]
    public async Task Every_resource_enforces_identity_permissions_and_tenant_read_write_isolation(string resource)
    {
        var tenant = Guid.NewGuid();
        using var owner = fixture.Client(tenant, All);
        var pipeline = await CreatePipeline(owner);
        var customer = await CreateCustomer(owner);
        object input; object update; Guid id;
        if (resource == "pipelines") { id = pipeline.Id; input = new PipelineInput("Other", [new("New", 10)]); update = new UpdatePipelineInput(1, PipelineValues(pipeline)); }
        else if (resource == "opportunities") { var values = OpportunityValues(pipeline); var row = await CreateOpportunity(owner, values); id = row.Id; input = values; update = new UpdateOpportunityInput(1, values); }
        else { var values = Document(customer); var row = await CreateDocument(owner, resource, values); id = row.Id; input = values; update = new UpdateDocumentInput(1, values); }
        var route = "/api/sales/" + resource;
        using var anonymous = fixture.Factory.CreateClient();
        using var denied = fixture.Client(tenant, []);
        using var other = fixture.Client(Guid.NewGuid(), All);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(route)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await denied.GetAsync(route)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await denied.PostAsJsonAsync(route, input)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await denied.PutAsJsonAsync($"{route}/{id}", update)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await denied.DeleteAsync($"{route}/{id}?expectedVersion=1")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"{route}/{id}")).StatusCode);
        Assert.Empty((await other.GetFromJsonAsync<JsonElement>(route)).GetProperty("items").EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await other.PutAsJsonAsync($"{route}/{id}", update)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"{route}/{id}?expectedVersion=1")).StatusCode);
        if (resource != "pipelines")
        {
            Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync($"{route}/{id}/status", new StatusInput(1, resource == "opportunities" ? "Won" : resource == "quotes" ? "Sent" : "Confirmed"))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await denied.PostAsJsonAsync($"{route}/{id}/status", new StatusInput(1, "Invalid"))).StatusCode);
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.GetAsync(route + "?pageSize=101")).StatusCode);
        using var forged = fixture.IdentityClient(Guid.NewGuid().ToString(), tenant, additionalClaims: [new Claim("permission", "sales." + resource + ".read")]);
        Assert.Equal(HttpStatusCode.Forbidden, (await forged.GetAsync(route)).StatusCode);
    }
    [Fact]
    public async Task Foreign_stages_customers_and_opportunities_are_rejected_and_links_remain_consistent()
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant, All);
        using var foreign = fixture.Client(Guid.NewGuid(), All);
        var pipeline = await CreatePipeline(client);
        var foreignPipeline = await CreatePipeline(foreign);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/sales/opportunities",
            OpportunityValues(pipeline) with { StageId = foreignPipeline.Stages[0].Id })).StatusCode);
        var customer = await CreateCustomer(client);
        var otherCustomer = await CreateCustomer(client);
        var foreignCustomer = await CreateCustomer(foreign);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/sales/quotes", Document(foreignCustomer))).StatusCode);
        var foreignOpportunity = await CreateOpportunity(foreign, OpportunityValues(foreignPipeline));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/sales/quotes", Document(customer, foreignOpportunity.Id))).StatusCode);
        var opportunity = await CreateOpportunity(client, OpportunityValues(pipeline, customer));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/sales/quotes", Document(otherCustomer, opportunity.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/sales/quotes", Document(customer, opportunity.Id) with { Currency = "EUR" })).StatusCode);
        await CreateDocument(client, "quotes", Document(customer, opportunity.Id));
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"/api/sales/opportunities/{opportunity.Id}",
            new UpdateOpportunityInput(1, OpportunityValues(pipeline, otherCustomer)))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"/api/sales/opportunities/{opportunity.Id}?expectedVersion=1")).StatusCode);
        using var noCustomerRead = fixture.Client(tenant, All.Where(p => p != CustomerPermissions.Read));
        Assert.Equal(HttpStatusCode.Forbidden, (await noCustomerRead.PostAsJsonAsync("/api/sales/orders", Document(customer))).StatusCode);
        using var noOpportunityRead = fixture.Client(tenant, All.Where(p => p != SalesPermissions.OpportunitiesRead));
        Assert.Equal(HttpStatusCode.Forbidden, (await noOpportunityRead.PostAsJsonAsync("/api/sales/orders", Document(customer, opportunity.Id))).StatusCode);
    }
    [Theory]
    [InlineData("opportunities", "sales.opportunity")]
    [InlineData("quotes", "sales.quote")]
    [InlineData("orders", "sales.order")]
    public async Task Custom_fields_validate_redact_preserve_and_filter_every_business_record(string resource, string entity)
    {
        var tenant = Guid.NewGuid();
        using var admin = fixture.Client(tenant, All);
        var pipeline = await CreatePipeline(admin);
        var customer = await CreateCustomer(admin);
        await Define(admin, entity, "visible");
        await Define(admin, entity, "secret_code", permission: SalesPermissions.PipelinesDelete);
        using var values = JsonDocument.Parse("{\"visible\":\"hello\",\"secret_code\":\"sensitive\"}");
        JsonElement row;
        if (resource == "opportunities") row = await Read<JsonElement>(await admin.PostAsJsonAsync("/api/sales/opportunities", OpportunityValues(pipeline, customer, values.RootElement)), HttpStatusCode.Created);
        else row = await Read<JsonElement>(await admin.PostAsJsonAsync("/api/sales/" + resource, Document(customer, fields: values.RootElement)), HttpStatusCode.Created);
        var id = row.GetProperty("id").GetGuid();
        using var limited = fixture.Client(tenant, All.Where(p => p != SalesPermissions.PipelinesDelete));
        var redacted = await limited.GetFromJsonAsync<JsonElement>($"/api/sales/{resource}/{id}");
        Assert.False(redacted.GetProperty("customFields").TryGetProperty("secret_code", out _));
        using var changed = JsonDocument.Parse("{\"visible\":\"changed\"}");
        object update = resource == "opportunities" ? new UpdateOpportunityInput(1, OpportunityValues(pipeline, customer, changed.RootElement))
            : new UpdateDocumentInput(1, Document(customer, fields: changed.RootElement));
        Assert.Equal(HttpStatusCode.OK, (await limited.PutAsJsonAsync($"/api/sales/{resource}/{id}", update)).StatusCode);
        var preserved = await admin.GetFromJsonAsync<JsonElement>($"/api/sales/{resource}/{id}");
        Assert.Equal("sensitive", preserved.GetProperty("customFields").GetProperty("secret_code").GetString());
        var page = await limited.GetFromJsonAsync<JsonElement>($"/api/sales/{resource}?customField=visible&customValue=%22changed%22");
        Assert.Single(page.GetProperty("items").EnumerateArray());
        Assert.Equal(HttpStatusCode.Forbidden, (await limited.GetAsync($"/api/sales/{resource}?customField=secret_code&customValue=%22sensitive%22")).StatusCode);
        object forbidden = resource == "opportunities" ? new UpdateOpportunityInput(2, OpportunityValues(pipeline, customer, values.RootElement))
            : new UpdateDocumentInput(2, Document(customer, fields: values.RootElement));
        Assert.Equal(HttpStatusCode.Forbidden, (await limited.PutAsJsonAsync($"/api/sales/{resource}/{id}", forbidden)).StatusCode);
        using var invalid = JsonDocument.Parse("{\"visible\":123}");
        object bad = resource == "opportunities" ? new UpdateOpportunityInput(2, OpportunityValues(pipeline, customer, invalid.RootElement))
            : new UpdateDocumentInput(2, Document(customer, fields: invalid.RootElement));
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync($"/api/sales/{resource}/{id}", bad)).StatusCode);
    }
    [Fact]
    public async Task Conversion_does_not_copy_quote_custom_fields_and_replay_applies_current_order_redaction()
    {
        var tenant = Guid.NewGuid();
        using var admin = fixture.Client(tenant, All);
        var customer = await CreateCustomer(admin);
        await Define(admin, "sales.quote", "quote_only");
        await Define(admin, "sales.order", "secret_code", permission: SalesPermissions.PipelinesDelete);
        using var quoteJson = JsonDocument.Parse("{\"quote_only\":\"private quote payload\"}");
        var quote = await CreateDocument(admin, "quotes", Document(customer, fields: quoteJson.RootElement));
        await Transition(admin, "quotes", quote.Id, 1, "Sent");
        await Transition(admin, "quotes", quote.Id, 2, "Accepted");
        using var orderJson = JsonDocument.Parse("{\"secret_code\":\"private order payload\"}");
        var order = await Read<DocumentResponse>(await admin.PostAsJsonAsync($"/api/sales/quotes/{quote.Id}/convert", new ConvertQuoteInput(3, orderJson.RootElement)), HttpStatusCode.OK);
        Assert.False(order.CustomFields.TryGetProperty("quote_only", out _));
        using var limited = fixture.Client(tenant, All.Where(p => p != SalesPermissions.PipelinesDelete));
        var replay = await Read<DocumentResponse>(await limited.PostAsJsonAsync($"/api/sales/quotes/{quote.Id}/convert", new ConvertQuoteInput(3)), HttpStatusCode.OK);
        Assert.Equal(order.Id, replay.Id);
        Assert.False(replay.CustomFields.TryGetProperty("secret_code", out _));
        using var noRead = fixture.Client(tenant, All.Where(p => p != SalesPermissions.OrdersRead));
        Assert.Equal(HttpStatusCode.Forbidden, (await noRead.PostAsJsonAsync($"/api/sales/quotes/{quote.Id}/convert", new ConvertQuoteInput(3))).StatusCode);
    }
    [Fact]
    public async Task Direct_wolverine_calls_require_access_before_validation_and_reject_invalid_lines_without_writes()
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant, All);
        var customer = await CreateCustomer(client);
        await Authenticated(client, async bus =>
        {
            await Assert.ThrowsAsync<ValidationException>(() => bus.InvokeAsync<DocumentResponse>(
                new CreateDocumentCommand(DocumentKind.Quote, Document(customer) with { Lines = [new("Bad", 0, 10)] })));
            await Assert.ThrowsAsync<ValidationException>(() => bus.InvokeAsync<PagedResult<OpportunityResponse>>(new ListOpportunitiesQuery(0, 101)));
            await Assert.ThrowsAsync<ValidationException>(() => bus.InvokeAsync<PipelineResponse>(new CreatePipelineCommand(new PipelineInput("", []))));
        });
        using var denied = fixture.Client(tenant, []);
        await Authenticated(denied, async bus => await Assert.ThrowsAsync<RequestAccessDeniedException>(() =>
            bus.InvokeAsync<DocumentResponse>(new CreateDocumentCommand(DocumentKind.Order, Document(customer) with { Lines = [] }))));
        await using var db = fixture.SalesContext(tenant);
        Assert.Empty(await db.Quotes.ToArrayAsync());
        Assert.Empty(await db.Orders.ToArrayAsync());
    }
    [Fact]
    public async Task Composite_foreign_keys_and_detached_tenant_predicates_protect_the_database()
    {
        var tenant = Guid.NewGuid(); var attacker = Guid.NewGuid();
        using var client = fixture.Client(tenant, All);
        using var other = fixture.Client(attacker, All);
        var pipeline = await CreatePipeline(client);
        var foreignPipeline = await CreatePipeline(other);
        var customer = await CreateCustomer(client);
        var foreignCustomer = await CreateCustomer(other);
        await using (var db = fixture.SalesContext(tenant))
        {
            db.Opportunities.Add(Opportunity.Create(tenant, "Forged stage", null, pipeline.Id, foreignPipeline.Stages[0].Id, 10, null, 1, "PLN", null, null));
            var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            Assert.Equal("23503", Assert.IsType<PostgresException>(error.InnerException).SqlState);
        }
        await using (var db = fixture.SalesContext(tenant))
        {
            db.Orders.Add(Order.Create(tenant, "SO-forged", "Forged customer", foreignCustomer, null, "PLN", [new("A", 1, 1)], null));
            var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            Assert.Equal("23503", Assert.IsType<PostgresException>(error.InnerException).SqlState);
        }
        var quote = await CreateDocument(client, "quotes", Document(customer));
        await using (var db = fixture.SalesContext(attacker))
        {
            var spoof = Quote.Create(attacker, quote.Number, "Spoofed", foreignCustomer, null, "PLN", [new("A", 1, 1)], null);
            db.Entry(spoof).Property(q => q.Id).CurrentValue = quote.Id;
            db.Attach(spoof);
            db.Entry(spoof).Property(q => q.Title).IsModified = true;
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync());
        }
        Assert.Equal(quote.Title, (await client.GetFromJsonAsync<DocumentResponse>($"/api/sales/quotes/{quote.Id}"))!.Title);
    }
    [Fact]
    public async Task Number_allocation_rolls_back_with_transaction_and_is_scoped_by_tenant_and_kind()
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant, All);
        var customer = await CreateCustomer(client);
        await Authenticated(client, async (_, provider) =>
        {
            var db = provider.GetRequiredService<SalesDbContext>();
            var operations = provider.GetRequiredService<SalesOperations>();
            await using var tx = await db.Database.BeginTransactionAsync();
            Assert.EndsWith("-000001", await operations.NextNumberAsync(DocumentKind.Quote, default));
            await tx.RollbackAsync();
        });
        Assert.EndsWith("-000001", (await CreateDocument(client, "quotes", Document(customer))).Number);
        Assert.EndsWith("-000001", (await CreateDocument(client, "orders", Document(customer))).Number);
        using var other = fixture.Client(Guid.NewGuid(), All);
        var otherCustomer = await CreateCustomer(other);
        Assert.EndsWith("-000001", (await CreateDocument(other, "quotes", Document(otherCustomer))).Number);
    }
    [Fact]
    public async Task Stage_archive_and_opportunity_creation_are_serialized_on_the_pipeline()
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant, All);
        var pipeline = await CreatePipeline(client);
        await using var db = fixture.SalesContext(tenant);
        await using var tx = await db.Database.BeginTransactionAsync();
        var locked = await db.Pipelines.FromSqlInterpolated($"SELECT * FROM sales.pipelines WHERE \"Id\" = {pipeline.Id} AND \"TenantId\" = {tenant} FOR UPDATE")
            .Include(p => p.Stages).AsSplitQuery().SingleAsync();
        locked.Update(1, locked.Name, true, locked.Stages.Select(s => new StageDefinition(s.Id, s.Name, s.Probability, s.Position != 0)));
        await db.SaveChangesAsync();
        var pending = client.PostAsJsonAsync("/api/sales/opportunities", OpportunityValues(pipeline));
        await using var observer = fixture.OperationsContext();
        var blocked = false;
        for (var i = 0; i < 50 && !blocked; i++)
        {
            blocked = await observer.Database.SqlQueryRaw<bool>("SELECT EXISTS(SELECT 1 FROM pg_stat_activity WHERE datname=current_database() AND wait_event_type='Lock' AND query LIKE '%FROM sales.pipelines%') AS \"Value\"").SingleAsync();
            if (!blocked) await Task.Delay(100);
        }
        Assert.True(blocked, "Opportunity creation did not acquire the pipeline transaction lock.");
        await tx.CommitAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await pending).StatusCode);
        Assert.Empty(await db.Opportunities.AsNoTracking().ToArrayAsync());
    }
    [Fact]
    public async Task Conversion_save_failure_rolls_back_both_aggregates_counter_audit_and_source_events()
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant, All);
        var customer = await CreateCustomer(client);
        var quote = await AcceptedQuote(client, customer);
        var collision = Order.Create(tenant, $"SO-{DateTimeOffset.UtcNow.Year}-000001", "Conflicting import", customer, null, "PLN", [new("A", 1, 1)], null);
        await using (var db = fixture.SalesContext(tenant))
        {
            db.Orders.Add(collision);
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync($"/api/sales/quotes/{quote.Id}/convert", new ConvertQuoteInput(3))).StatusCode);
        await using (var db = fixture.SalesContext(tenant))
        {
            Assert.Equal("Accepted", (await db.Quotes.SingleAsync(q => q.Id == quote.Id)).Status);
            Assert.False(await db.Orders.AnyAsync(o => o.SourceQuoteId == quote.Id));
        }
        await using (var evidence = fixture.OperationsContext())
            Assert.Equal(3, await evidence.Audit.CountAsync(e => e.EntityId == quote.Id));
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/sales/orders/{collision.Id}?expectedVersion=1")).StatusCode);
        var order = await Read<DocumentResponse>(await client.PostAsJsonAsync($"/api/sales/quotes/{quote.Id}/convert", new ConvertQuoteInput(3)), HttpStatusCode.OK);
        Assert.EndsWith("-000001", order.Number);
    }
    [Fact]
    public async Task Concurrent_document_creation_gets_distinct_transactional_numbers()
    {
        using var client = fixture.Client(Guid.NewGuid(), All);
        var customer = await CreateCustomer(client);
        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => client.PostAsJsonAsync("/api/sales/orders", Document(customer))));
        var documents = new List<DocumentResponse>();
        foreach (var response in responses) documents.Add(await Read<DocumentResponse>(response, HttpStatusCode.Created));
        Assert.Equal(8, documents.Select(d => d.Number).Distinct().Count());
        Assert.Equal(Enumerable.Range(1, 8), documents.Select(d => int.Parse(d.Number.Split('-')[2])).Order());
    }
    [Fact]
    public async Task Client_cannot_override_tenant_identifiers_numbers_totals_or_quote_provenance()
    {
        var tenant = Guid.NewGuid();
        using var client = fixture.Client(tenant, All);
        var customer = await CreateCustomer(client);
        var injected = Guid.NewGuid();
        var response = await client.PostAsJsonAsync("/api/sales/orders", new
        {
            title = "Controlled", customerId = customer, currency = "PLN", lines = new[] { new { description = "A", quantity = 1, unitNetPrice = 10, taxRate = 23 } },
            id = injected, tenantId = injected, number = "FORGED", netTotal = 9999, grossTotal = 9999, sourceQuoteId = injected, version = 99, status = "Completed"
        });
        var order = await Read<DocumentResponse>(response, HttpStatusCode.Created);
        Assert.NotEqual(injected, order.Id);
        Assert.NotEqual("FORGED", order.Number);
        Assert.Equal(12.3m, order.GrossTotal);
        Assert.Null(order.SourceQuoteId);
        Assert.Equal("Draft", order.Status);
        Assert.Equal(1, order.Version);
        await using var db = fixture.SalesContext(tenant);
        Assert.True(await db.Orders.AnyAsync(o => o.Id == order.Id));
        using var other = fixture.Client(Guid.NewGuid(), All);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync($"/api/sales/quotes/{order.Id}/convert", new ConvertQuoteInput(1))).StatusCode);
    }

    private static async Task<T> Read<T>(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"Expected {expected}, got {response.StatusCode}: {body}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }
    private static Task<PipelineResponse> CreatePipeline(HttpClient client) => Post<PipelineResponse>(client, "/api/sales/pipelines",
        new PipelineInput("Main", [new("New", 10), new("Negotiation", 70)]));
    private static Task<OpportunityResponse> CreateOpportunity(HttpClient client, OpportunityInput values) => Post<OpportunityResponse>(client, "/api/sales/opportunities", values);
    private static Task<DocumentResponse> CreateDocument(HttpClient client, string resource, DocumentInput values) => Post<DocumentResponse>(client, "/api/sales/" + resource, values);
    private static async Task<Guid> CreateCustomer(HttpClient client) => (await Post<CustomerResponse>(client, "/api/customers", new CustomerInput("Acme"))).Id;
    private static async Task<T> Post<T>(HttpClient client, string url, object value) => await Read<T>(await client.PostAsJsonAsync(url, value), HttpStatusCode.Created);
    private static async Task<DocumentResponse> AcceptedQuote(HttpClient client, Guid customer)
    {
        var quote = await CreateDocument(client, "quotes", Document(customer));
        await Transition(client, "quotes", quote.Id, 1, "Sent");
        return await Transition(client, "quotes", quote.Id, 2, "Accepted");
    }
    private static Task<DocumentResponse> Transition(HttpClient client, string resource, Guid id, long version, string status) =>
        TransitionCore(client, resource, id, new StatusInput(version, status));
    private static async Task<DocumentResponse> TransitionCore(HttpClient client, string resource, Guid id, StatusInput input) =>
        await Read<DocumentResponse>(await client.PostAsJsonAsync($"/api/sales/{resource}/{id}/status", input), HttpStatusCode.OK);
    private static async Task Define(HttpClient client, string entity, string key, bool required = false, string? permission = null) =>
        await Read<FieldDefinitionResponse>(await client.PostAsJsonAsync("/api/custom-field-definitions",
            new CreateFieldInput(entity, key, "Text", new(key, Required: required, ReadPermission: permission, WritePermission: permission))), HttpStatusCode.Created);
    private Task Authenticated(HttpClient token, Func<IMessageBus, Task> action) => Authenticated(token, (bus, _) => action(bus));
    private async Task Authenticated(HttpClient token, Func<IMessageBus, IServiceProvider, Task> action)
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
            await action(scope.ServiceProvider.GetRequiredService<IMessageBus>(), scope.ServiceProvider);
        }
        finally { accessor.HttpContext = previous; }
    }
}
