using System.Text.Json;
using OpenNexus.Platform.Domain;

namespace OpenNexus.Modules.Sales.Domain;

public sealed class Quote : TenantEntity, IAggregateRoot
{
    public static IReadOnlyList<string> EditableStatuses { get; } = Array.AsReadOnly(new[] { "Draft" });
    public static IReadOnlyList<StatusTransition> StatusTransitions { get; } = Array.AsReadOnly(new StatusTransition[]
    {
        new("Draft", "Sent"), new("Sent", "Draft"), new("Sent", "Accepted"), new("Sent", "Rejected"), new("Sent", "Expired")
    });
    public static StatusTransition ConversionTransition { get; } = new("Accepted", "Converted");
    private JsonDocument _customFields = JsonDocument.Parse("{}");
    private JsonDocument _lines = JsonDocument.Parse("[]");
    public string Number { get; private set; } = "";
    public string Title { get; private set; } = "";
    public Guid CustomerId { get; private set; }
    public Guid? OpportunityId { get; private set; }
    public string Currency { get; private set; } = "";
    public string Status { get; private set; } = "Draft";
    public string? StatusReason { get; private set; }
    public DateTimeOffset? StatusChangedAt { get; private set; }
    public decimal NetTotal { get; private set; }
    public decimal TaxTotal { get; private set; }
    public decimal GrossTotal { get; private set; }
    public long Version { get; private set; } = 1;
    public DateOnly? ValidUntil { get; private set; }
    public JsonElement CustomFields => _customFields.RootElement.Clone();
    public IReadOnlyList<SalesLine> Lines => Array.AsReadOnly(_lines.Deserialize<SalesLine[]>()!);
    private Quote() { }
    private Quote(Guid tenantId) : base(tenantId) { }

    public static Quote Create(Guid tenantId, string number, string title, Guid customerId, Guid? opportunityId,
        string currency, IEnumerable<SalesLine> lines, JsonElement? fields, DateOnly? validUntil = null)
    {
        var document = new Quote(tenantId);
        document.Number = DomainRules.Text(number, 40, "document_number");
        document.Configure(title, customerId, opportunityId, currency, lines, fields, validUntil);
        return document;
    }
    public void Update(long expectedVersion, string title, Guid customerId, Guid? opportunityId,
        string currency, IEnumerable<SalesLine> lines, JsonElement? fields, DateOnly? validUntil = null)
    {
        SalesRules.Version(Version, expectedVersion);
        if (!EditableStatuses.Contains(Status)) SalesRules.Conflict("document_locked", "Only Draft document content can be edited.");
        Configure(title, customerId, opportunityId, currency, lines, fields, validUntil);
        Version++;
    }
    public void Transition(long expectedVersion, string status, string? reason = null)
    {
        SalesRules.Version(Version, expectedVersion);
        if (!StatusTransitions.Contains(new StatusTransition(Status, status)))
            SalesRules.Conflict("quote_transition", "The requested quote transition is not allowed.");
        var expired = ValidUntil is { } until && until < DateOnly.FromDateTime(DateTime.UtcNow);
        if ((status is "Sent" or "Accepted") && expired)
            SalesRules.Conflict("quote_expired", "The quote validity date has passed.");
        if (status == "Expired" && !expired)
            SalesRules.Conflict("quote_not_expired", "The quote validity date has not passed.");
        var details = SalesRules.OptionalText(reason, 1000, "status_reason");
        Status = status; StatusReason = details; StatusChangedAt = DateTimeOffset.UtcNow; Version++;
    }

    public void MarkConverted(long expectedVersion)
    {
        SalesRules.Version(Version, expectedVersion);
        if (Status != ConversionTransition.From) SalesRules.Conflict("quote_not_accepted", "Only an accepted quote can become an order.");
        Status = ConversionTransition.To; StatusChangedAt = DateTimeOffset.UtcNow; Version++;
    }

    public void EnsureDeletable(long expectedVersion)
    {
        SalesRules.Version(Version, expectedVersion);
        if (!EditableStatuses.Contains(Status)) SalesRules.Conflict("document_locked", "Only Draft documents can be deleted.");
    }
    private void Configure(string title, Guid customerId, Guid? opportunityId, string currency,
        IEnumerable<SalesLine> lines, JsonElement? fields, DateOnly? validUntil)
    {
        var text = DomainRules.Text(title, 200, "document_title");
        DomainRules.Identifier(customerId, "customer_id");
        SalesRules.OptionalId(opportunityId, "opportunity_id");
        var code = SalesRules.Currency(currency);
        var values = SalesRules.Lines(lines);
        var json = SalesRules.Fields(fields);
        var serialized = JsonSerializer.SerializeToDocument(values);
        Title = text; CustomerId = customerId; OpportunityId = opportunityId; Currency = code;
        _lines = serialized; _customFields = json;
        NetTotal = values.Sum(line => line.NetAmount); TaxTotal = values.Sum(line => line.TaxAmount);
        GrossTotal = NetTotal + TaxTotal; ValidUntil = validUntil;
    }
}
