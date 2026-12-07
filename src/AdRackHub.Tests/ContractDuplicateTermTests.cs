using AdRackHub.Models;
using Xunit;

namespace AdRackHub.Tests;

public class ContractDuplicateTermTests
{
    [Fact]
    public void StartAndEndEachAdvanceOneYear()
    {
        var term = BillingDueCalculator.NextDuplicateTerm(
            new DateOnly(2026, 1, 1),
            new DateOnly(2026, 12, 31));

        Assert.Equal(new DateOnly(2027, 1, 1), term.Start);
        Assert.Equal(new DateOnly(2027, 12, 31), term.End);
    }

    [Fact]
    public void AStartAlreadyPastTheEndStaysInsideTheNewYear()
    {
        var term = BillingDueCalculator.NextDuplicateTerm(
            new DateOnly(2027, 1, 1),
            new DateOnly(2026, 12, 31));

        Assert.Equal(new DateOnly(2027, 1, 1), term.Start);
        Assert.Equal(new DateOnly(2027, 12, 31), term.End);
    }

    [Fact]
    public void ABlankStartStaysBlank()
    {
        var term = BillingDueCalculator.NextDuplicateTerm(null, new DateOnly(2026, 12, 31));

        Assert.Null(term.Start);
        Assert.Equal(new DateOnly(2027, 12, 31), term.End);
    }

    [Fact]
    public void ASeasonalTermKeepsItsMonths()
    {
        var term = BillingDueCalculator.NextDuplicateTerm(
            new DateOnly(2026, 3, 1),
            new DateOnly(2026, 10, 31));

        Assert.Equal(new DateOnly(2027, 3, 1), term.Start);
        Assert.Equal(new DateOnly(2027, 10, 31), term.End);
    }

    [Fact]
    public void AProposalCopiesAsAProposal()
    {
        var source = Sample(isProposal: true);
        var copy = ContractDuplicator.Copy(source, "MEDINA COUNTY CVB 2027", new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31));

        Assert.True(copy.IsProposal);
        Assert.Equal(source.NextBillDate, copy.NextBillDate);
        Assert.Equal(source.BillingAnchorMonth, copy.BillingAnchorMonth);
        Assert.Equal(source.Term, copy.Term);
        Assert.Equal(source.ServiceMonthMask, copy.ServiceMonthMask);
        Assert.Equal(new DateOnly(2027, 1, 1), copy.ContractStartDate);
        Assert.Equal(new DateOnly(2027, 12, 31), copy.ContractEndDate);
    }

    [Fact]
    public void AContractCopiesAsAContract()
    {
        var source = Sample(isProposal: false);
        var copy = ContractDuplicator.Copy(source, "MEDINA COUNTY CVB 2027", new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31));

        Assert.False(copy.IsProposal);
        Assert.Equal(source.NextBillDate, copy.NextBillDate);
        Assert.Equal(source.BillingAnchorMonth, copy.BillingAnchorMonth);
        Assert.Equal(source.Notes, copy.Notes);
        Assert.Equal(source.InvoiceNotes, copy.InvoiceNotes);
    }

    [Theory]
    [InlineData("Oldham County Tourism 2026", "Oldham County Tourism 2027")]
    [InlineData("MEDINA COUNTY CVB 2026", "MEDINA COUNTY CVB 2027")]
    [InlineData("Plan 2026-2027", "Plan 2027-2028")]
    [InlineData("County 2026 Tourism", "County 2027 Tourism")]
    [InlineData("No year here", "No year here")]
    [InlineData("I-65 Exit 202", "I-65 Exit 202")]
    [InlineData("", "")]
    public void AYearInTheNameAdvancesOneYear(string source, string expected)
    {
        Assert.Equal(expected, ContractDuplicator.AdvanceNameYear(source));
    }

    private static CustomerContract Sample(bool isProposal) => new()
    {
        CustomerId = 206,
        ContractName = "MEDINA COUNTY CVB 2026",
        Term = BillingFrequency.Annual,
        BillingMonthCount = 12,
        BillingAnchorMonth = 1,
        ServiceMonthMask = 4095,
        AdvertisingSpaces = 1,
        IsProposal = isProposal,
        ContractStartDate = new DateOnly(2026, 1, 1),
        ContractEndDate = new DateOnly(2026, 12, 31),
        NextBillDate = isProposal ? null : new DateOnly(2027, 1, 1),
        Notes = "Keep the racks stocked.",
        InvoiceNotes = "Net 30",
        DriversNotes = "Call ahead"
    };
}
