using OpenNexus.Modules.Activities.Domain;
using OpenNexus.Modules.Sales.Domain;
using OpenNexus.Platform.Core.Metadata;
using OpenNexus.Platform.Core.Security;
using OpenNexus.Platform.Domain;

namespace OpenNexusApi.Tests.Unit;

public sealed class EntityOperationTests
{
    [Fact]
    public void Registry_deep_snapshots_operations_and_all_nested_collections()
    {
        var grants = new[] { "records.read" }; var conditionGrants = new[] { "records.read" };
        var states = new[] { "Open" }; var initial = new[] { "Open" }; var constraints = new[] { "references" };
        var transitions = new[] { new OperationTransitionMetadata("Open", "Closed") };
        var conditions = new[] { new ConditionalOperationPermission("selected", conditionGrants) };
        var operations = new[] { new EntityOperationMetadata("update", "PUT", "/api/records/{id}", grants,
            "body.expectedVersion", states, initial, transitions, conditions, constraints) };
        var registry = new EntityMetadataRegistry([new("records.record", "records", "Record", "records.read", [], operations)], Catalog());
        grants[0] = "tampered"; conditionGrants[0] = "tampered"; states[0] = "tampered";
        initial[0] = "tampered"; constraints[0] = "tampered"; transitions[0] = new("A", "B");
        conditions[0] = new("tampered", []); operations[0] = operations[0] with { Key = "tampered" };
        var stored = Assert.Single(registry.Entities).Operations!;
        var value = Assert.Single(stored);
        Assert.Equal("update", value.Key);
        Assert.Equal("records.read", Assert.Single(value.RequiredPermissions));
        Assert.Equal("Open", Assert.Single(value.AllowedRecordStatuses!));
        Assert.Equal("Open", Assert.Single(value.InitialStatuses!));
        Assert.Equal("references", Assert.Single(value.Constraints!));
        Assert.Equal(new("Open", "Closed"), Assert.Single(value.Transitions!));
        Assert.Equal("records.read", Assert.Single(Assert.Single(value.ConditionalPermissions!).RequiredPermissions));
        Assert.Throws<NotSupportedException>(() => ((IList<EntityOperationMetadata>)stored).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<string>)value.RequiredPermissions).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<string>)Assert.Single(value.ConditionalPermissions!).RequiredPermissions).Clear());
    }

    [Theory]
    [InlineData("duplicate")]
    [InlineData("unknown_permission")]
    [InlineData("unknown_conditional")]
    [InlineData("unknown_read")]
    [InlineData("method")]
    [InlineData("version")]
    [InlineData("read_version")]
    [InlineData("self_transition")]
    [InlineData("duplicate_transition")]
    public void Invalid_operation_registrations_are_rejected(string problem)
    {
        var operation = new EntityOperationMetadata("update", "PUT", "/api/records/{id}", ["records.read"], "body.expectedVersion");
        operation = problem switch
        {
            "unknown_permission" => operation with { RequiredPermissions = ["unknown"] },
            "unknown_conditional" => operation with { ConditionalPermissions = [new("selected", ["unknown"])] },
            "method" => operation with { HttpMethod = "INVENTED" },
            "version" => operation with { ExpectedVersionLocation = "header.auto-version" },
            "read_version" => operation with { HttpMethod = "GET" },
            "self_transition" => operation with { Transitions = [new("Open", "Open")] },
            "duplicate_transition" => operation with { Transitions = [new("A", "B"), new("A", "B")] },
            _ => operation
        };
        var entity = new EntityMetadata("records.record", "records", "Record",
            problem == "unknown_read" ? "unknown" : "records.read", [], problem == "duplicate" ? [operation, operation] : [operation]);
        Assert.Throws<InvalidOperationException>(() => new EntityMetadataRegistry([entity], Catalog()));
    }

    [Theory]
    [InlineData("Draft", "Confirmed", true)]
    [InlineData("Draft", "Cancelled", true)]
    [InlineData("Confirmed", "Completed", true)]
    [InlineData("Confirmed", "Cancelled", true)]
    [InlineData("Confirmed", "Draft", false)]
    [InlineData("Completed", "Confirmed", false)]
    [InlineData("Cancelled", "Draft", false)]
    public void Order_transition_catalog_matches_aggregate_behavior(string from, string to, bool allowed)
    {
        var order = Order.Create(Guid.NewGuid(), "SO-test", "Test", Guid.NewGuid(), null, "PLN", [new("Line", 1, 1)], null);
        if (from != "Draft")
        {
            if (from == "Completed") { order.Transition(1, "Confirmed"); order.Transition(2, "Completed"); }
            else order.Transition(1, from);
        }
        Assert.Equal(allowed, Order.StatusTransitions.Contains(new StatusTransition(from, to)));
        if (allowed) { order.Transition(order.Version, to); Assert.Equal(to, order.Status); }
        else Assert.Throws<DomainException>(() => order.Transition(order.Version, to));
    }

    [Theory]
    [InlineData("Open", "Won", true)]
    [InlineData("Open", "Lost", true)]
    [InlineData("Won", "Open", true)]
    [InlineData("Lost", "Open", true)]
    [InlineData("Won", "Lost", false)]
    [InlineData("Lost", "Won", false)]
    [InlineData("Open", "Open", false)]
    public void Opportunity_transition_catalog_matches_aggregate_behavior(string from, string to, bool allowed)
    {
        var value = Opportunity.Create(Guid.NewGuid(), "Deal", null, Guid.NewGuid(), Guid.NewGuid(), 20, null, 1, "PLN", null, null);
        if (from != "Open") value.Transition(1, from, "Reason", 20);
        Assert.Equal(allowed, Opportunity.StatusTransitions.Contains(new StatusTransition(from, to)));
        if (allowed) { value.Transition(value.Version, to, "Reason", 20); Assert.Equal(to, value.Status); }
        else Assert.Throws<DomainException>(() => value.Transition(value.Version, to, "Reason", 20));
    }

    [Theory]
    [InlineData("Planned", "InProgress", true)]
    [InlineData("Planned", "Completed", true)]
    [InlineData("Planned", "Cancelled", true)]
    [InlineData("InProgress", "Planned", true)]
    [InlineData("InProgress", "Completed", true)]
    [InlineData("InProgress", "Cancelled", true)]
    [InlineData("Completed", "Planned", true)]
    [InlineData("Cancelled", "Planned", true)]
    [InlineData("Completed", "InProgress", false)]
    [InlineData("Cancelled", "Completed", false)]
    public void Activity_transition_catalog_matches_aggregate_behavior(string from, string to, bool allowed)
    {
        var value = Activity.Create(Guid.NewGuid(), "Task");
        if (from != "Planned") value.Update(1, "Task", "Task", from, null, null, null, null, null, null, null);
        Assert.Equal(allowed, Activity.StatusTransitions.Contains(new StatusTransition(from, to)));
        if (allowed) { value.Update(value.Version, "Task", "Task", to, null, null, null, null, null, null, null); Assert.Equal(to, value.Status.ToString()); }
        else Assert.Throws<DomainException>(() => value.Update(value.Version, "Task", "Task", to, null, null, null, null, null, null, null));
    }

    [Fact]
    public void Quote_conversion_is_separate_and_record_validity_still_limits_declared_transitions()
    {
        var quote = Quote.Create(Guid.NewGuid(), "Q-test", "Quote", Guid.NewGuid(), null, "PLN", [new("Line", 1, 1)], null,
            DateOnly.FromDateTime(DateTime.UtcNow).AddDays(10));
        quote.Transition(1, "Sent");
        Assert.Contains(new StatusTransition("Sent", "Expired"), Quote.StatusTransitions);
        Assert.Throws<DomainException>(() => quote.Transition(2, "Expired"));
        quote.Transition(2, "Accepted");
        Assert.DoesNotContain(Quote.ConversionTransition, Quote.StatusTransitions);
        Assert.Throws<DomainException>(() => quote.Transition(3, "Converted"));
        quote.MarkConverted(3);
        Assert.Equal(Quote.ConversionTransition.To, quote.Status);
    }

    private static PermissionCatalog Catalog() => new([new("records.read")]);
}
