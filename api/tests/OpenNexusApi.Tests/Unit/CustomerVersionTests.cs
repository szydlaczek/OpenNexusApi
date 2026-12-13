using System.Text.Json;
using OpenNexus.Modules.Customers.Domain;
using OpenNexus.Platform.Domain;

namespace OpenNexusApi.Tests.Unit;

public sealed class CustomerVersionTests
{
    [Fact]
    public void Creation_starts_at_one_and_each_successful_edit_increments_once()
    {
        var customer = Customer.Create(Guid.NewGuid(), "Original");
        Assert.Equal(1, customer.Version);
        customer.Update(1, "Original", null, null, "Lead", null);
        Assert.Equal(2, customer.Version);
        using var fields = JsonDocument.Parse("{\"value\":42}");
        customer.Update(2, "Original", null, null, "Lead", fields.RootElement);
        Assert.Equal(3, customer.Version);
        Assert.Equal(42, customer.CustomFields.GetProperty("value").GetInt32());
        customer.EnsureVersion(3);
        Assert.Equal(3, customer.Version);
        Assert.Throws<DomainException>(() => customer.EnsureVersion(2));
    }

    [Fact]
    public void Basic_edits_check_version_and_details_without_replacing_custom_values()
    {
        using var fields = JsonDocument.Parse("""{"legacy":[1,null]}""");
        var customer = Customer.Create(Guid.NewGuid(), "Original", customFields: fields.RootElement);
        Assert.Throws<DomainException>(() => customer.UpdateBasics(2, "Stale", null, null, "Active"));
        Assert.Throws<DomainException>(() => customer.UpdateBasics(1, "Invalid", null, null, "Unknown"));
        Assert.Equal("Original", customer.Name);
        customer.UpdateBasics(1, " Edited ", null, null, "Active");
        Assert.Equal(2, customer.Version);
        Assert.Equal("Edited", customer.Name);
        Assert.True(JsonElement.DeepEquals(fields.RootElement, customer.CustomFields));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(2)]
    public void Wrong_versions_reject_edit_and_delete_without_changing_the_root(long version)
    {
        using var fields = JsonDocument.Parse("{\"value\":42}");
        var customer = Customer.Create(Guid.NewGuid(), "Original", customFields: fields.RootElement);
        Assert.Equal("customer_version_conflict", Assert.Throws<DomainException>(() =>
            customer.Update(version, "Changed", null, null, "Active", null)).Code);
        Assert.Throws<DomainException>(() => customer.EnsureVersion(version));
        Assert.Equal(1, customer.Version);
        Assert.Equal("Original", customer.Name);
        Assert.Equal(CustomerStatus.Lead, customer.Status);
        Assert.Equal(42, customer.CustomFields.GetProperty("value").GetInt32());
    }

    [Theory]
    [InlineData("", null, "Lead", "{}")]
    [InlineData("Changed", "invalid", "Lead", "{}")]
    [InlineData("Changed", null, "Unknown", "{}")]
    [InlineData("Changed", null, "Active", "[]")]
    public void Invalid_values_do_not_consume_a_version_or_partially_update(string name, string? email, string status, string json)
    {
        using var original = JsonDocument.Parse("{\"value\":42}");
        using var invalid = JsonDocument.Parse(json);
        var customer = Customer.Create(Guid.NewGuid(), "Original", "original@example.com", customFields: original.RootElement);
        Assert.Throws<DomainException>(() => customer.Update(1, name, email, null, status, invalid.RootElement));
        Assert.Equal(1, customer.Version);
        Assert.Equal("Original", customer.Name);
        Assert.Equal("original@example.com", customer.Email);
        Assert.Equal(CustomerStatus.Lead, customer.Status);
        Assert.Equal(42, customer.CustomFields.GetProperty("value").GetInt32());
    }
}
