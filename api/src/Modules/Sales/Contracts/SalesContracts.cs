using System.Text.Json;
using OpenNexus.Modules.Sales.Domain;

namespace OpenNexus.Modules.Sales.Contracts;

public sealed record StageInput(string Name, int Probability, bool IsActive = true, Guid? Id = null);
public sealed record PipelineInput(string Name, IReadOnlyList<StageInput> Stages, bool IsActive = true);
public sealed record UpdatePipelineInput(long ExpectedVersion, PipelineInput Values);
public sealed record StageResponse(Guid Id, string Name, int Position, int Probability, bool IsActive);
public sealed record PipelineResponse(Guid Id, string Name, bool IsActive, long Version, IReadOnlyList<StageResponse> Stages)
{
    public static PipelineResponse From(Pipeline value) => new(value.Id, value.Name, value.IsActive, value.Version,
        value.Stages.OrderBy(s => s.Position).Select(s => new StageResponse(s.Id, s.Name, s.Position, s.Probability, s.IsActive)).ToArray());
}
public sealed record OpportunityInput(string Title, Guid PipelineId, Guid StageId, decimal Amount, string Currency,
    Guid? CustomerId = null, string? Description = null, DateOnly? ExpectedCloseOn = null, JsonElement? CustomFields = null, Guid? ContactId = null);
public sealed record UpdateOpportunityInput(long ExpectedVersion, OpportunityInput Values);
public sealed record StatusInput(long ExpectedVersion, string Status, string? Reason = null);
public sealed record OpportunityResponse(Guid Id, string Title, string? Description, Guid PipelineId, Guid StageId,
    Guid? CustomerId, decimal Amount, string Currency, int Probability, string Status, DateOnly? ExpectedCloseOn,
    DateTimeOffset? ClosedAt, string? LostReason, long Version, JsonElement CustomFields, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, Guid? ContactId)
{
    public static OpportunityResponse From(Opportunity value, JsonElement fields) => new(value.Id, value.Title, value.Description,
        value.PipelineId, value.StageId, value.CustomerId, value.Amount, value.Currency, value.Probability, value.Status,
        value.ExpectedCloseOn, value.ClosedAt, value.LostReason, value.Version, fields, value.CreatedAt, value.UpdatedAt, value.ContactId);
}
public sealed record LineInput(string Description, decimal Quantity, decimal UnitNetPrice, decimal DiscountPercent = 0, decimal TaxRate = 0)
{
    public SalesLine ToDomain() => new(Description, Quantity, UnitNetPrice, DiscountPercent, TaxRate);
}
public sealed record DocumentInput(string Title, Guid CustomerId, string Currency, IReadOnlyList<LineInput> Lines,
    Guid? OpportunityId = null, DateOnly? ValidUntil = null, JsonElement? CustomFields = null);
public sealed record UpdateDocumentInput(long ExpectedVersion, DocumentInput Values);
public sealed record ConvertQuoteInput(long ExpectedVersion, JsonElement? OrderCustomFields = null);
public sealed record LineResponse(string Description, decimal Quantity, decimal UnitNetPrice, decimal DiscountPercent,
    decimal TaxRate, decimal NetAmount, decimal TaxAmount, decimal GrossAmount)
{
    public static LineResponse From(SalesLine line) => new(line.Description, line.Quantity, line.UnitNetPrice, line.DiscountPercent,
        line.TaxRate, line.NetAmount, line.TaxAmount, line.GrossAmount);
}
public sealed record DocumentResponse(Guid Id, string Kind, string Number, string Title, Guid CustomerId, Guid? OpportunityId,
    string Currency, string Status, string? StatusReason, DateTimeOffset? StatusChangedAt, DateOnly? ValidUntil,
    Guid? SourceQuoteId, Guid? ConvertedOrderId, IReadOnlyList<LineResponse> Lines, decimal NetTotal, decimal TaxTotal,
    decimal GrossTotal, long Version, JsonElement CustomFields, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    public static DocumentResponse From(Quote value, JsonElement fields, Guid? orderId = null) => new(value.Id, "Quote", value.Number,
        value.Title, value.CustomerId, value.OpportunityId, value.Currency, value.Status, value.StatusReason, value.StatusChangedAt,
        value.ValidUntil, null, orderId, value.Lines.Select(LineResponse.From).ToArray(), value.NetTotal, value.TaxTotal, value.GrossTotal,
        value.Version, fields, value.CreatedAt, value.UpdatedAt);
    public static DocumentResponse From(Order value, JsonElement fields) => new(value.Id, "Order", value.Number,
        value.Title, value.CustomerId, value.OpportunityId, value.Currency, value.Status, value.StatusReason, value.StatusChangedAt,
        null, value.SourceQuoteId, null, value.Lines.Select(LineResponse.From).ToArray(), value.NetTotal, value.TaxTotal, value.GrossTotal,
        value.Version, fields, value.CreatedAt, value.UpdatedAt);
}
