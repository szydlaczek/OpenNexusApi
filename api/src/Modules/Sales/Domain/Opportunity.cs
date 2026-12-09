using System.Text.Json;
using OpenNexus.Platform.Domain;

namespace OpenNexus.Modules.Sales.Domain;

public sealed class Opportunity : TenantEntity, IAggregateRoot
{
    public static IReadOnlyList<string> EditableStatuses { get; } = Array.AsReadOnly(new[] { "Open" });
    public static IReadOnlyList<StatusTransition> StatusTransitions { get; } = Array.AsReadOnly(new StatusTransition[]
    {
        new("Open", "Won"), new("Open", "Lost"), new("Won", "Open"), new("Lost", "Open")
    });
    private JsonDocument _customFields = JsonDocument.Parse("{}");
    public string Title { get; private set; } = "";
    public string? Description { get; private set; }
    public Guid PipelineId { get; private set; }
    public Guid StageId { get; private set; }
    public Guid? CustomerId { get; private set; }
    public Guid? ContactId { get; private set; }
    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = "";
    public int Probability { get; private set; }
    public string Status { get; private set; } = "Open";
    public DateOnly? ExpectedCloseOn { get; private set; }
    public DateTimeOffset? ClosedAt { get; private set; }
    public string? LostReason { get; private set; }
    public long Version { get; private set; } = 1;
    public JsonElement CustomFields => _customFields.RootElement.Clone();
    private Opportunity() { }
    private Opportunity(Guid tenantId) : base(tenantId) { }

    public static Opportunity Create(Guid tenantId, string title, string? description, Guid pipelineId, Guid stageId,
        int probability, Guid? customerId, decimal amount, string currency, DateOnly? expectedCloseOn, JsonElement? fields, Guid? contactId = null)
    {
        var opportunity = new Opportunity(tenantId);
        opportunity.Configure(title, description, pipelineId, stageId, probability, customerId, amount, currency, expectedCloseOn, fields, contactId);
        return opportunity;
    }
    public void Update(long expectedVersion, string title, string? description, Guid pipelineId, Guid stageId,
        int probability, Guid? customerId, decimal amount, string currency, DateOnly? expectedCloseOn, JsonElement? fields, Guid? contactId = null)
    {
        SalesRules.Version(Version, expectedVersion);
        if (!EditableStatuses.Contains(Status)) SalesRules.Conflict("opportunity_closed", "Reopen the opportunity before editing.");
        Configure(title, description, pipelineId, stageId, probability, customerId, amount, currency, expectedCloseOn, fields, contactId);
        Version++;
    }
    public void Transition(long expectedVersion, string status, string? reason, int selectedStageProbability)
    {
        SalesRules.Version(Version, expectedVersion);
        if (status is not ("Open" or "Won" or "Lost")) SalesRules.Invalid("status", "Use Open, Won or Lost.");
        if (!StatusTransitions.Contains(new StatusTransition(Status, status)))
            SalesRules.Conflict("opportunity_transition", "Close an open opportunity or explicitly reopen a closed opportunity.");
        if (selectedStageProbability is < 0 or > 100) SalesRules.Invalid("probability", "Probability must be 0-100.");
        var lostReason = status == "Lost" ? DomainRules.Text(reason, 1000, "lost_reason") : null;
        Status = status; LostReason = lostReason;
        ClosedAt = status == "Open" ? null : DateTimeOffset.UtcNow;
        Probability = status switch { "Won" => 100, "Lost" => 0, _ => selectedStageProbability };
        Version++;
    }
    public void EnsureDeletable(long expectedVersion)
    {
        SalesRules.Version(Version, expectedVersion);
        if (!EditableStatuses.Contains(Status)) SalesRules.Conflict("opportunity_closed", "Closed opportunities cannot be deleted.");
    }
    private void Configure(string title, string? description, Guid pipelineId, Guid stageId, int probability,
        Guid? customerId, decimal amount, string currency, DateOnly? expectedCloseOn, JsonElement? fields, Guid? contactId)
    {
        var text = DomainRules.Text(title, 200, "opportunity_title");
        var details = SalesRules.OptionalText(description, 4000, "description");
        DomainRules.Identifier(pipelineId, "pipeline_id"); DomainRules.Identifier(stageId, "stage_id");
        SalesRules.OptionalId(customerId, "customer_id");
        SalesRules.OptionalId(contactId, "contact_id");
        if (contactId is not null && customerId is null)
            SalesRules.Invalid("contact_customer_required", "Select a customer before selecting a contact.");
        if (probability is < 0 or > 100) SalesRules.Invalid("probability", "Probability must be 0-100.");
        var value = SalesRules.Number(amount, 0, 1_000_000_000_000m, 2, "amount");
        var code = SalesRules.Currency(currency);
        var json = SalesRules.Fields(fields);
        Title = text; Description = details; PipelineId = pipelineId; StageId = stageId;
        Probability = probability; CustomerId = customerId; ContactId = contactId; Amount = value; Currency = code;
        ExpectedCloseOn = expectedCloseOn; _customFields = json;
    }
}

public static class OpportunityContactPolicy
{
    public static bool MatchesCustomer(Guid? customerId, Guid? contactCustomerId) =>
        customerId is not null && customerId == contactCustomerId;
}
