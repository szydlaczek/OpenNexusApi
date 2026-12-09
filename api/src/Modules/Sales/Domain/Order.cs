using System.Text.Json;
using OpenNexus.Platform.Domain;

namespace OpenNexus.Modules.Sales.Domain;

public sealed class Order : TenantEntity, IAggregateRoot
{
    public static IReadOnlyList<string> EditableStatuses { get; } = Array.AsReadOnly(new[] { "Draft" });
    public static IReadOnlyList<StatusTransition> StatusTransitions { get; } = Array.AsReadOnly(new StatusTransition[]
    {
        new("Draft", "Confirmed"), new("Draft", "Cancelled"), new("Confirmed", "Completed"), new("Confirmed", "Cancelled")
    });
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
    public Guid? SourceQuoteId { get; private set; }
    public JsonElement CustomFields => _customFields.RootElement.Clone();
    public IReadOnlyList<SalesLine> Lines => Array.AsReadOnly(_lines.Deserialize<SalesLine[]>()!);
    private Order() { }
    private Order(Guid tenantId) : base(tenantId) { }

    public static Order Create(Guid tenantId, string number, string title, Guid customerId, Guid? opportunityId,
        string currency, IEnumerable<SalesLine> lines, JsonElement? fields, Guid? sourceQuoteId = null)
    {
        var document = new Order(tenantId);
        document.Number = DomainRules.Text(number, 40, "document_number");
        document.SourceQuoteId = SalesRules.OptionalId(sourceQuoteId, "source_quote_id");
        document.Configure(title, customerId, opportunityId, currency, lines, fields);
        return document;
    }
    public void Update(long expectedVersion, string title, Guid customerId, Guid? opportunityId,
        string currency, IEnumerable<SalesLine> lines, JsonElement? fields)
    {
        SalesRules.Version(Version, expectedVersion);
        if (!EditableStatuses.Contains(Status)) SalesRules.Conflict("document_locked", "Only Draft document content can be edited.");
        Configure(title, customerId, opportunityId, currency, lines, fields);
        Version++;
    }
    public void Transition(long expectedVersion, string status, string? reason = null)
    {
        SalesRules.Version(Version, expectedVersion);
        if (!StatusTransitions.Contains(new StatusTransition(Status, status)))
            SalesRules.Conflict("order_transition", "The requested order transition is not allowed.");
        var details = SalesRules.OptionalText(reason, 1000, "status_reason");
        Status = status; StatusReason = details; StatusChangedAt = DateTimeOffset.UtcNow; Version++;
    }

    public void EnsureDeletable(long expectedVersion)
    {
        SalesRules.Version(Version, expectedVersion);
        if (!EditableStatuses.Contains(Status)) SalesRules.Conflict("document_locked", "Only Draft documents can be deleted.");
        if (SourceQuoteId is not null) SalesRules.Conflict("conversion_history", "Orders converted from quotes must be retained; cancel the order instead.");
    }
    private void Configure(string title, Guid customerId, Guid? opportunityId, string currency,
        IEnumerable<SalesLine> lines, JsonElement? fields)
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
        GrossTotal = NetTotal + TaxTotal;
    }
}
