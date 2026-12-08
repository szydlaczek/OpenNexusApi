using System.Globalization;
using System.Text.Json;
using OpenNexus.Modules.Sales.Domain;
using OpenNexus.Platform.Domain;

namespace OpenNexusApi.Tests.Unit;

public sealed class SalesDomainTests
{
    [Theory]
    [InlineData("0.005", "0", "0.01", "0.00", "0.01")]
    [InlineData("0.05", "10", "0.05", "0.01", "0.06")]
    [InlineData("100", "23", "100.00", "23.00", "123.00")]
    public void Lines_round_net_then_tax_away_from_zero(string price, string rate, string net, string tax, string gross)
    {
        decimal Parse(string value) => decimal.Parse(value, CultureInfo.InvariantCulture);
        var line = new SalesLine("Service", 1, Parse(price), taxRate: Parse(rate));
        Assert.Equal(Parse(net), line.NetAmount);
        Assert.Equal(Parse(tax), line.TaxAmount);
        Assert.Equal(Parse(gross), line.GrossAmount);
    }
    [Theory]
    [InlineData(0, 10, 0, 23)]
    [InlineData(-1, 10, 0, 23)]
    [InlineData(1, -1, 0, 23)]
    [InlineData(1, 10, 101, 23)]
    [InlineData(1, 10, 0, 101)]
    [InlineData(1000001, 10, 0, 23)]
    public void Invalid_line_factors_cannot_bypass_the_domain(int quantity, int price, int discount, int tax) =>
        Assert.Throws<DomainException>(() => new SalesLine("Line", quantity, price, discount, tax));
    [Fact]
    public void Precision_caps_and_discount_are_enforced_before_totals()
    {
        Assert.Throws<DomainException>(() => new SalesLine("Line", 0.0001m, 1));
        Assert.Throws<DomainException>(() => new SalesLine("Line", 1, 0.00001m));
        Assert.Throws<DomainException>(() => new SalesLine("Line", 1_000_000, 1_000_000_000));
        var discounted = new SalesLine("Discounted", 2, 100, 12.5m, 23);
        Assert.Equal(175, discounted.NetAmount);
        Assert.Equal(40.25m, discounted.TaxAmount);
        var free = new SalesLine("Free", 1, 100, 100, 23);
        Assert.Equal(0, free.GrossAmount);
    }
    [Fact]
    public void Quote_totals_are_the_sum_of_rounded_lines_and_survive_json_materialization()
    {
        var quote = Quote.Create(Guid.NewGuid(), "Q-1", "Quote", Guid.NewGuid(), null, " pln ",
            [new("A", 1, 0.005m), new("B", 1, 0.005m)], null);
        Assert.Equal("PLN", quote.Currency);
        Assert.Equal(0.02m, quote.NetTotal);
        Assert.Equal(0.02m, quote.Lines.Sum(l => l.NetAmount));
        Assert.Throws<DomainException>(() => quote.Update(1, "Changed", quote.CustomerId, null, "JPY", [new("A", 1, 1)], null));
        Assert.Equal("Quote", quote.Title);
        Assert.Equal(1, quote.Version);
        Assert.Equal(0.02m, quote.NetTotal);
    }
    [Fact]
    public void Quote_lifecycle_locks_commercial_content_and_conversion_requires_acceptance()
    {
        var quote = NewQuote();
        Assert.Throws<DomainException>(() => quote.MarkConverted(1));
        quote.Transition(1, "Sent");
        Assert.Throws<DomainException>(() => quote.Update(2, "Changed", quote.CustomerId, null, "PLN", [new("B", 1, 50)], null));
        Assert.Throws<DomainException>(() => quote.EnsureDeletable(2));
        quote.Transition(2, "Draft");
        quote.Update(3, "Changed", quote.CustomerId, null, "PLN", [new("B", 1, 50)], null);
        quote.Transition(4, "Sent");
        quote.Transition(5, "Accepted");
        Assert.Throws<DomainException>(() => quote.Transition(6, "Converted"));
        quote.MarkConverted(6);
        Assert.Equal("Converted", quote.Status);
        Assert.Equal(7, quote.Version);
        Assert.Equal(TimeSpan.Zero, quote.StatusChangedAt!.Value.Offset);
        Assert.Throws<DomainException>(() => quote.Transition(7, "Draft"));
    }
    [Fact]
    public void Expired_quotes_cannot_be_sent_or_accepted_and_nonexpired_quotes_cannot_expire()
    {
        var past = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1);
        var quote = NewQuote(past);
        Assert.Throws<DomainException>(() => quote.Transition(1, "Sent"));
        Assert.Equal("Draft", quote.Status);
        Assert.Equal(1, quote.Version);
        var current = NewQuote();
        current.Transition(1, "Sent");
        Assert.Throws<DomainException>(() => current.Transition(2, "Expired"));
        Assert.Equal("Sent", current.Status);
        current.Transition(2, "Rejected");
        Assert.Throws<DomainException>(() => current.Transition(3, "Draft"));
    }
    [Fact]
    public void Orders_have_controlled_transitions_and_converted_drafts_are_retained()
    {
        var order = Order.Create(Guid.NewGuid(), "SO-1", "Order", Guid.NewGuid(), null, "EUR", [new("A", 1, 10)], null);
        Assert.Throws<DomainException>(() => order.Transition(1, "Completed"));
        order.Transition(1, "Confirmed");
        Assert.Throws<DomainException>(() => order.Update(2, "Changed", order.CustomerId, null, "EUR", [new("B", 1, 20)], null));
        order.Transition(2, "Completed");
        Assert.Throws<DomainException>(() => order.Transition(3, "Cancelled"));
        var converted = Order.Create(Guid.NewGuid(), "SO-2", "Converted", Guid.NewGuid(), null, "EUR", [new("A", 1, 10)], null, Guid.NewGuid());
        Assert.Throws<DomainException>(() => converted.EnsureDeletable(1));
        converted.Transition(1, "Cancelled");
        Assert.Equal("Cancelled", converted.Status);
    }
    [Fact]
    public void Pipelines_preserve_stage_ids_and_validate_the_entire_edit_before_mutating()
    {
        var pipeline = Pipeline.Create(Guid.NewGuid(), "Main", true, [new(null, "New", 10), new(null, "Negotiation", 70)]);
        var original = pipeline.Stages.ToArray();
        Assert.Throws<DomainException>(() => pipeline.Update(1, "Changed", true,
            [new(original[0].Id, "New name", 20), new(original[1].Id, "new NAME", 70)]));
        Assert.Equal("Main", pipeline.Name);
        Assert.Equal("New", pipeline.Stages[0].Name);
        Assert.Equal(1, pipeline.Version);
        Assert.Throws<DomainException>(() => pipeline.Update(1, "Main", true, [new(original[0].Id, "New", 10)]));
        Assert.Throws<DomainException>(() => pipeline.Update(1, "Main", true,
            [new(Guid.NewGuid(), "Foreign", 10), new(original[1].Id, "Negotiation", 70)]));
        pipeline.Update(1, "Main", true, [new(original[1].Id, "Negotiation", 80), new(original[0].Id, "New", 10, false)]);
        Assert.Equal(original[1].Id, pipeline.Stages.Single(s => s.Position == 0).Id);
        Assert.False(pipeline.Stages.Single(s => s.Id == original[0].Id).IsActive);
        Assert.Equal(2, pipeline.Version);
    }
    [Fact]
    public void Opportunity_loss_reopen_and_atomic_edit_rules_work_without_http()
    {
        var opportunity = NewOpportunity();
        Assert.Throws<DomainException>(() => opportunity.Transition(1, "Lost", null, 30));
        Assert.Equal("Open", opportunity.Status);
        Assert.Equal(1, opportunity.Version);
        opportunity.Transition(1, "Lost", "Competitor", 30);
        Assert.Equal(0, opportunity.Probability);
        Assert.NotNull(opportunity.ClosedAt);
        Assert.Throws<DomainException>(() => opportunity.Update(2, "Other", null, opportunity.PipelineId, opportunity.StageId,
            30, null, 100, "PLN", null, null));
        Assert.Throws<DomainException>(() => opportunity.Transition(2, "Won", null, 30));
        opportunity.Transition(2, "Open", null, 70);
        Assert.Equal(70, opportunity.Probability);
        Assert.Null(opportunity.ClosedAt);
        Assert.Null(opportunity.LostReason);
        Assert.Throws<DomainException>(() => opportunity.Update(3, "Other", null, opportunity.PipelineId, opportunity.StageId,
            80, null, 1.001m, "PLN", null, null));
        Assert.Equal("Deal", opportunity.Title);
        Assert.Equal(70, opportunity.Probability);
        opportunity.Transition(3, "Won", null, 70);
        Assert.Equal(100, opportunity.Probability);
        Assert.Throws<DomainException>(() => opportunity.EnsureDeletable(4));
    }
    [Theory]
    [InlineData("Null")]
    [InlineData("Empty")]
    [InlineData("Array")]
    public void Invalid_document_collections_and_custom_fields_are_rejected(string invalid)
    {
        if (invalid == "Null")
            Assert.Throws<DomainException>(() => Quote.Create(Guid.NewGuid(), "Q", "Quote", Guid.NewGuid(), null, "PLN", null!, null));
        else if (invalid == "Empty")
            Assert.Throws<DomainException>(() => Quote.Create(Guid.NewGuid(), "Q", "Quote", Guid.NewGuid(), null, "PLN", [], null));
        else
        {
            using var json = JsonDocument.Parse("[]");
            Assert.Throws<DomainException>(() => Quote.Create(Guid.NewGuid(), "Q", "Quote", Guid.NewGuid(), null, "PLN", [new("A", 1, 1)], json.RootElement));
        }
    }
    private static Quote NewQuote(DateOnly? until = null) => Quote.Create(Guid.NewGuid(), "Q-1", "Quote", Guid.NewGuid(), null,
        "PLN", [new("Service", 1, 100, taxRate: 23)], null, until);
    private static Opportunity NewOpportunity() => Opportunity.Create(Guid.NewGuid(), "Deal", null, Guid.NewGuid(), Guid.NewGuid(),
        30, null, 100, "PLN", null, null);
}
