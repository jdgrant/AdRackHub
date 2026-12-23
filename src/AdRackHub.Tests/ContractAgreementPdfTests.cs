using AdRackHub.Models;
using AdRackHub.Services;
using Xunit;

namespace AdRackHub.Tests;

public class ContractAgreementPdfTests
{
    [Fact]
    public void ProposalDownloadNameIncludesTheProposalName()
    {
        var proposal = new CustomerContract
        {
            IsProposal = true,
            ContractName = "2027 Season",
            Customer = new Customer { CustomerName = "Shipshewana Trading Place" }
        };
        var contract = new CustomerContract
        {
            IsProposal = false,
            ContractName = "2027 Season",
            Customer = new Customer { CustomerName = "Shipshewana Trading Place" }
        };
        var sameName = new CustomerContract
        {
            IsProposal = true,
            ContractName = "Shipshewana Trading Place",
            Customer = new Customer { CustomerName = "Shipshewana Trading Place" }
        };

        Assert.Equal(
            "Ad-Rack Proposal - Shipshewana Trading Place - 2027 Season.pdf",
            ContractAgreementPdfGenerator.DownloadFileName(proposal));
        Assert.Equal(
            "Ad-Rack Contract - Shipshewana Trading Place.pdf",
            ContractAgreementPdfGenerator.DownloadFileName(contract));
        Assert.Equal(
            "Ad-Rack Proposal - Shipshewana Trading Place.pdf",
            ContractAgreementPdfGenerator.DownloadFileName(sameName));
    }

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

    [Fact]
    public void SeasonalSixMonthBillIsTheSeasonNotTheStartMonth()
    {
        var contract = new CustomerContract
        {
            BillingMonthCount = 6,
            Term = BillingFrequency.Monthly,
            ServiceMonthMask = SubscribedMonths.BuildMask([4, 5, 6, 7, 8, 9]),
            ContractStartDate = new DateOnly(2027, 11, 1),
            ContractEndDate = new DateOnly(2028, 9, 30),
            ContractRoutes =
            [
                new CustomerContractRoute
                {
                    BillingAmount = 175m * 6,
                    Route = new Route { RouteName = "Greater Louisville, KY Route", Price = 175m * 12 }
                },
                new CustomerContractRoute
                {
                    BillingAmount = 160m * 6,
                    Route = new Route { RouteName = "Lexington-Frankfort, KY Route", Price = 160m * 12 }
                }
            ]
        };

        var model = ContractAgreementPdfGenerator.Build(contract);

        Assert.Equal(6, ContractAgreementPdfGenerator.MonthsDueEachBilling(contract));
        Assert.Equal(335m, model.MonthlyTotal);
        Assert.Equal(2010m, model.AmountDue);
        Assert.Equal("Amount due each billing:", model.AmountDueLabel);
    }

    [Fact]
    public void QuarterlyYearRoundBillIsThreeMonths()
    {
        var contract = new CustomerContract
        {
            BillingMonthCount = 3,
            Term = BillingFrequency.Quarterly,
            ServiceMonthMask = SubscribedMonths.AllMonthsMask,
            ContractRoutes =
            [
                new CustomerContractRoute
                {
                    BillingAmount = 424m * 3,
                    Route = new Route { RouteName = "Mid-Tennessee Route", Price = 424m * 12 }
                }
            ]
        };

        var model = ContractAgreementPdfGenerator.Build(contract);

        Assert.Equal(424m, model.MonthlyTotal);
        Assert.Equal(1272m, model.AmountDue);
    }

    [Fact]
    public void EmbeddedTermsUseTheCrestwoodShippingAddress()
    {
        var rewritten = ContractTermsSource.WithCurrentShippingAddress(
            """
            SHIP BROCHURES PREPAID, INCLUDING PREPAYMENT FOR INSIDE GROUND-LEVEL DELIVERY AND LIFT-GATE SERVICE IF NEEDED, TO:

            AD-RACK
            C/O PUBLIC STORAGE, UNIT A-44
            3520 CHAMBERLAIN LANE
            LOUISVILLE, KY 40241
            """);

        Assert.Contains("AD-RACK SERVICES LLC", rewritten);
        Assert.Contains("7311 HWY 329 #905", rewritten);
        Assert.Contains("CRESTWOOD, KY 40014", rewritten);
        Assert.DoesNotContain("CHAMBERLAIN", rewritten);
        Assert.DoesNotContain("PUBLIC STORAGE", rewritten);
    }
}
