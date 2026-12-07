using System.Text.Json;
using OpenNexus.Modules.Metadata.Domain;
using OpenNexus.Platform.Domain;

namespace OpenNexusApi.Tests.Unit;

public sealed class CustomFieldDefinitionTests
{
    [Theory]
    [InlineData(CustomFieldType.Text, "\"hello\"", true)]
    [InlineData(CustomFieldType.Text, "123", false)]
    [InlineData(CustomFieldType.Integer, "12", true)]
    [InlineData(CustomFieldType.Integer, "12.5", false)]
    [InlineData(CustomFieldType.Integer, "9223372036854775808", false)]
    [InlineData(CustomFieldType.Integer, "\"12\"", false)]
    [InlineData(CustomFieldType.Decimal, "12.50", true)]
    [InlineData(CustomFieldType.Decimal, "\"12.50\"", false)]
    [InlineData(CustomFieldType.Boolean, "true", true)]
    [InlineData(CustomFieldType.Boolean, "false", true)]
    [InlineData(CustomFieldType.Boolean, "0", false)]
    [InlineData(CustomFieldType.Date, "\"2024-02-29\"", true)]
    [InlineData(CustomFieldType.Date, "\"2025-02-29\"", false)]
    [InlineData(CustomFieldType.Date, "\"2025-1-2\"", false)]
    [InlineData(CustomFieldType.Date, "\"2025-01-02T00:00:00Z\"", false)]
    [InlineData(CustomFieldType.Select, "\"a\"", true)]
    [InlineData(CustomFieldType.Select, "\"c\"", false)]
    [InlineData(CustomFieldType.MultiSelect, "[\"a\",\"b\"]", true)]
    [InlineData(CustomFieldType.MultiSelect, "[]", true)]
    [InlineData(CustomFieldType.MultiSelect, "[\"a\",\"a\"]", false)]
    [InlineData(CustomFieldType.MultiSelect, "[\"c\"]", false)]
    [InlineData(CustomFieldType.MultiSelect, "[1]", false)]
    [InlineData(CustomFieldType.MultiSelect, "\"a\"", false)]
    public void Values_are_validated_without_HTTP_or_database(CustomFieldType type, string json, bool valid)
    {
        var choices = type is CustomFieldType.Select or CustomFieldType.MultiSelect ? new[] { "a", "b" } : null;
        var field = Create(type, new("Field", Options: choices));
        using var value = JsonDocument.Parse(json);
        Assert.Equal(valid, field.ValidateValue(value.RootElement) is null);
    }

    [Theory]
    [InlineData(CustomFieldType.Text, "\"   \"")]
    [InlineData(CustomFieldType.Integer, "null")]
    [InlineData(CustomFieldType.MultiSelect, "[]")]
    public void Required_fields_reject_empty_and_missing_values(CustomFieldType type, string json)
    {
        var field = Create(type, new("Required", true, Options: type == CustomFieldType.MultiSelect ? ["a"] : null));
        using var value = JsonDocument.Parse(json);
        Assert.NotNull(field.ValidateValue(value.RootElement));
        Assert.NotNull(field.ValidateValue(default));
    }

    [Fact]
    public void Limits_configuration_is_atomic_and_options_are_copied()
    {
        var choices = new[] { "a", "b" };
        var field = Create(CustomFieldType.Select, new("Original", Options: choices));
        choices[0] = "changed";
        Assert.Equal("a", field.Options[0]);
        Assert.Throws<NotSupportedException>(() => ((IList<string>)field.Options)[0] = "changed");
        Assert.Throws<DomainException>(() => field.Update(new("New label", Options: ["a", "a"]), true, 1));
        Assert.Equal("Original", field.Label);
        Assert.Equal(1, field.Version);
        field.Archive(1);
        Assert.False(field.IsActive);
        Assert.Throws<DomainException>(() => field.Update(new("Stale", Options: ["a"]), true, 1));
        field.Update(new("Restored", Options: ["a"]), true, 2);
        Assert.True(field.IsActive);
        Assert.Equal(3, field.Version);
    }

    [Fact]
    public void Text_and_numeric_bounds_and_optional_nulls_are_enforced()
    {
        using var longText = JsonDocument.Parse("\"abcd\"");
        Assert.NotNull(Create(CustomFieldType.Text, new("Text", MaxLength: 3)).ValidateValue(longText.RootElement));
        var field = Create(CustomFieldType.Decimal, new("Number", Minimum: 1, Maximum: 2));
        using var low = JsonDocument.Parse("0.99");
        using var high = JsonDocument.Parse("2.01");
        using var exact = JsonDocument.Parse("2");
        using var empty = JsonDocument.Parse("null");
        Assert.NotNull(field.ValidateValue(low.RootElement));
        Assert.NotNull(field.ValidateValue(high.RootElement));
        Assert.Null(field.ValidateValue(exact.RootElement));
        Assert.Null(field.ValidateValue(empty.RootElement));
        Assert.Null(field.ValidateValue(default));
        Assert.Throws<DomainException>(() => Create(CustomFieldType.Decimal, new("Number", Minimum: 2, Maximum: 1)));
        Assert.Throws<DomainException>(() => Create(CustomFieldType.Boolean, new("Boolean", MaxLength: 10)));
    }

    [Theory]
    [InlineData("BadKey")]
    [InlineData("bad.key")]
    [InlineData("1bad")]
    [InlineData("")]
    public void Invalid_keys_are_rejected(string key) => Assert.Throws<DomainException>(() =>
        CustomFieldDefinition.Create(Guid.NewGuid(), "customers.customer", key, CustomFieldType.Text, new("Field")));

    private static CustomFieldDefinition Create(CustomFieldType type, FieldConfiguration configuration) =>
        CustomFieldDefinition.Create(Guid.NewGuid(), "customers.customer", "test_field", type, configuration);
}
