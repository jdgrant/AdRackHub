using AdRackHub.Models;
using AdRackHub.Services;
using Xunit;

namespace AdRackHub.Tests;

public class ContractAgreementPdfTests
{
    [Fact]
    public void ServiceMonthNote_IsOmittedForAFullYear()
    {
        Assert.Null(ContractAgreementPdfGenerator.ServiceMonthNote(SubscribedMonths.AllMonthsMask));
        Assert.Null(ContractAgreementPdfGenerator.ServiceMonthNote(0));
    }

    [Fact]
    public void ServiceMonthNote_ShowsTheBeginningAndEndMonth()
    {
        var mask = SubscribedMonths.BuildMask(new[] { 3, 4, 5, 6, 7, 8, 9, 10 });

        Assert.Equal("Service months: March through October.", ContractAgreementPdfGenerator.ServiceMonthNote(mask));
    }

    [Fact]
    public void ServiceMonthNote_KeepsAGapAsSeparateSpans()
    {
        var mask = SubscribedMonths.BuildMask(new[] { 4, 5, 6, 9 });

        Assert.Equal(
            "Service months: April through June and September.",
            ContractAgreementPdfGenerator.ServiceMonthNote(mask));
    }

    [Fact]
    public void Build_PutsTheMonthNoteOnAPartialContractAndAProposal()
    {
        var contract = new CustomerContract
        {
            ContractName = "Summer",
            IsProposal = true,
            ServiceMonthMask = SubscribedMonths.BuildMask(new[] { 6 })
        };

        var model = ContractAgreementPdfGenerator.Build(contract);

        Assert.True(model.IsProposal);
        Assert.Equal("Service months: June.", model.ServiceMonthNote);
    }
}
