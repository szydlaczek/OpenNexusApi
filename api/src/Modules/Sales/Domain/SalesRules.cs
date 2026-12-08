using System.Text.Json;
using OpenNexus.Platform.Domain;

namespace OpenNexus.Modules.Sales.Domain;

public enum DocumentKind { Quote, Order }

public static class SalesRules
{
    public static IReadOnlyList<string> Currencies { get; } = Array.AsReadOnly(new[] { "PLN", "EUR", "USD", "GBP", "CHF" });
    public static string Currency(string value)
    {
        var normalized = value?.Trim().ToUpperInvariant();
        if (normalized is null || !Currencies.Contains(normalized))
            Invalid("currency", "Use a supported two-decimal currency: PLN, EUR, USD, GBP or CHF.");
        return normalized!;
    }
    public static void Version(long actual, long expected)
    {
        if (expected <= 0 || actual != expected) Conflict("version_conflict", "The record has changed. Reload it before editing.");
    }
    public static decimal Number(decimal value, decimal minimum, decimal maximum, int decimals, string field)
    {
        if (value < minimum || value > maximum || decimal.Round(value, decimals) != value)
            Invalid(field, $"Invalid {field} range or precision.");
        return value;
    }
    public static Guid? OptionalId(Guid? id, string field) => id is { } value ? DomainRules.Identifier(value, field) : null;
    public static JsonDocument Fields(JsonElement? fields)
    {
        if (fields is { } value && (value.ValueKind != JsonValueKind.Object || value.GetRawText().Length > 16384))
            Invalid("custom_fields", "CustomFields must be an object up to 16384 characters.");
        return JsonDocument.Parse(fields?.GetRawText() ?? "{}");
    }
    public static string? OptionalText(string? value, int length, string field)
    {
        if (value?.Length > length) Invalid(field, $"{field} is too long.");
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
    public static IReadOnlyList<SalesLine> Lines(IEnumerable<SalesLine> lines)
    {
        var values = lines?.ToArray();
        if (values is null || values.Length is < 1 or > 100 || values.Any(line => line is null))
            Invalid("lines", "A document requires 1-100 valid lines.");
        return Array.AsReadOnly(values!);
    }
    public static void Invalid(string code, string message) => throw new DomainException("invalid_" + code, message, DomainFailure.InvalidValue);
    public static void Conflict(string code, string message) => throw new DomainException(code, message);
}

public sealed record SalesLine
{
    public string Description { get; }
    public decimal Quantity { get; }
    public decimal UnitNetPrice { get; }
    public decimal DiscountPercent { get; }
    public decimal TaxRate { get; }
    public decimal NetAmount => decimal.Round(Quantity * UnitNetPrice * (1 - DiscountPercent / 100), 2, MidpointRounding.AwayFromZero);
    public decimal TaxAmount => decimal.Round(NetAmount * TaxRate / 100, 2, MidpointRounding.AwayFromZero);
    public decimal GrossAmount => NetAmount + TaxAmount;

    public SalesLine(string description, decimal quantity, decimal unitNetPrice, decimal discountPercent = 0, decimal taxRate = 0)
    {
        Description = DomainRules.Text(description, 200, "line_description");
        Quantity = SalesRules.Number(quantity, 0.001m, 1_000_000m, 3, "quantity");
        UnitNetPrice = SalesRules.Number(unitNetPrice, 0, 1_000_000_000m, 4, "unit_net_price");
        DiscountPercent = SalesRules.Number(discountPercent, 0, 100, 2, "discount_percent");
        TaxRate = SalesRules.Number(taxRate, 0, 100, 2, "tax_rate");
        if (NetAmount > 1_000_000_000_000m) SalesRules.Invalid("line_amount", "Line net cannot exceed 1e12.");
    }
}
