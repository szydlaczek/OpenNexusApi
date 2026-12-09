using OpenNexus.Modules.Sales.Domain;
using OpenNexus.Platform.Domain;

namespace OpenNexusApi.Tests.Unit;

public sealed class OpportunityContactTests
{
    [Fact]
    public void Contact_selection_and_clearing_are_versioned_and_stale_changes_are_atomic()
    {
        var customer = Guid.NewGuid(); var contact = Guid.NewGuid();
        var opportunity = New(customer, contact);
        Assert.Equal(contact, opportunity.ContactId);
        Assert.Equal(1, opportunity.Version);
        opportunity.Update(1, "Changed", null, opportunity.PipelineId, opportunity.StageId, 20, customer, 100, "PLN", null, null);
        Assert.Null(opportunity.ContactId);
        Assert.Equal(2, opportunity.Version);
        Assert.Throws<DomainException>(() => opportunity.Update(1, "Stale", null, opportunity.PipelineId, opportunity.StageId,
            20, customer, 100, "PLN", null, null, contact));
        Assert.Null(opportunity.ContactId);
        Assert.Equal("Changed", opportunity.Title);
        Assert.Equal(2, opportunity.Version);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Contact_requires_a_customer_and_nonempty_id_without_partial_mutation(bool missingCustomer)
    {
        var customer = Guid.NewGuid(); var contact = Guid.NewGuid();
        var opportunity = New(customer, contact);
        var selectedCustomer = missingCustomer ? (Guid?)null : customer;
        var selectedContact = missingCustomer ? contact : Guid.Empty;
        Assert.Throws<DomainException>(() => New(selectedCustomer, selectedContact));
        Assert.Throws<DomainException>(() => opportunity.Update(1, "Invalid", null, opportunity.PipelineId, opportunity.StageId,
            20, selectedCustomer, 100, "PLN", null, null, selectedContact));
        Assert.Equal(customer, opportunity.CustomerId);
        Assert.Equal(contact, opportunity.ContactId);
        Assert.Equal("Deal", opportunity.Title);
        Assert.Equal(1, opportunity.Version);
    }

    [Fact]
    public void Closing_and_reopening_preserve_contact_and_closed_content_cannot_be_edited()
    {
        var opportunity = New(Guid.NewGuid(), Guid.NewGuid());
        var contact = opportunity.ContactId;
        opportunity.Transition(1, "Won", null, 20);
        Assert.Equal(contact, opportunity.ContactId);
        Assert.Throws<DomainException>(() => opportunity.Update(2, "Invalid", null, opportunity.PipelineId, opportunity.StageId,
            20, opportunity.CustomerId, 100, "PLN", null, null));
        Assert.Equal(contact, opportunity.ContactId);
        Assert.Equal(2, opportunity.Version);
        opportunity.Transition(2, "Open", null, 20);
        Assert.Equal(contact, opportunity.ContactId);
    }

    [Theory]
    [InlineData("same", true)]
    [InlineData("different", false)]
    [InlineData("unassigned", false)]
    [InlineData("no_customer", false)]
    [InlineData("both_null", false)]
    public void Contact_customer_policy_requires_the_same_assigned_customer(string scenario, bool expected)
    {
        var customer = Guid.NewGuid();
        Guid? selected = scenario is "no_customer" or "both_null" ? null : customer;
        Guid? assigned = scenario is "unassigned" or "both_null" ? null : scenario == "same" ? customer : Guid.NewGuid();
        Assert.Equal(expected, OpportunityContactPolicy.MatchesCustomer(selected, assigned));
    }

    private static Opportunity New(Guid? customer, Guid? contact) => Opportunity.Create(Guid.NewGuid(), "Deal", null,
        Guid.NewGuid(), Guid.NewGuid(), 20, customer, 100, "PLN", null, null, contact);
}
