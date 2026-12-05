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
}
