using AdRackHub.Models;
using Xunit;

namespace AdRackHub.Tests;

public class ForecastRenewalTests
{
    static readonly DateOnly ForecastStart = new(2026, 11, 1);

    [Fact]
    public void EndedQuarterlyContractBillsTheFullQuarterOnEveryCycleWhenRenewalIsAssumed()
    {
        var contract = QuarterlyContract(900m, new DateOnly(2027, 1, 1), new DateOnly(2026, 12, 31));

        var renewed = Forecast(contract, ignoreEndDate: true);
        var stopped = Forecast(contract, ignoreEndDate: false);

        Assert.Equal(0m, Month(stopped, 2027, 1));
        Assert.Equal(900m, Month(renewed, 2027, 1));
        Assert.Equal(900m, Month(renewed, 2027, 4));
        Assert.Equal(900m, Month(renewed, 2027, 7));
        Assert.Equal(900m, Month(renewed, 2027, 10));
        Assert.Equal(3600m, renewed.Sum(m => m.Amount));
    }

    [Fact]
    public void EndedMonthlyContractBillsEveryMonthWhenRenewalIsAssumed()
    {
        var contract = new CustomerContract
        {
            Id = 2,
            CustomerId = 1,
            ContractName = "Monthly",
            Term = BillingFrequency.Monthly,
            BillingMonthCount = 1,
            ServiceMonthMask = SubscribedMonths.AllMonthsMask,
            NextBillDate = new DateOnly(2027, 1, 1),
            ContractEndDate = new DateOnly(2026, 12, 31),
            ContractRoutes = new List<CustomerContractRoute> { new() { BillingAmount = 100m } }
        };

        var renewed = Forecast(contract, ignoreEndDate: true);

        Assert.Equal(100m, Month(renewed, 2026, 11));
        Assert.Equal(100m, Month(renewed, 2026, 12));
        Assert.Equal(100m, Month(renewed, 2027, 1));
        Assert.Equal(100m, Month(renewed, 2027, 10));
        Assert.Equal(1200m, renewed.Sum(m => m.Amount));
    }

    [Fact]
    public void RenewalStillSkipsMonthsThatAreOutOfService()
    {
        var contract = QuarterlyContract(900m, new DateOnly(2027, 1, 1), new DateOnly(2026, 12, 31));
        contract.ServiceMonthMask = SubscribedMonths.BuildMask([5, 6, 7, 8, 9, 10]);

        var renewed = Forecast(contract, ignoreEndDate: true);

        Assert.Equal(0m, Month(renewed, 2027, 1));
        Assert.Equal(600m, Month(renewed, 2027, 4));
        Assert.Equal(900m, Month(renewed, 2027, 7));
    }

    static decimal Month(IReadOnlyList<BillingMonthForecast> months, int year, int month) =>
        months.Single(m => m.Year == year && m.Month == month).Amount;

    [Fact]
    public void ProposalsAreIgnoredAndDoNotReplaceASignedContract()
    {
        var signed = QuarterlyContract(900m, new DateOnly(2027, 1, 1), new DateOnly(2026, 12, 31));
        signed.ContractRoutes = [HotelRoute(1, 900m)];
        var proposal = new CustomerContract
        {
            Id = 9,
            CustomerId = signed.CustomerId,
            ContractName = "2027 proposal",
            IsProposal = true,
            Term = BillingFrequency.Annual,
            BillingMonthCount = 12,
            ServiceMonthMask = SubscribedMonths.AllMonthsMask,
            ContractStartDate = new DateOnly(2027, 1, 1),
            NextBillDate = null,
            ContractRoutes = [HotelRoute(2, 2400m)]
        };

        var forecast = BillingForecastCalculator.Build([signed, proposal], ForecastStart, 12, 2027, 1, ignoreEndDate: true);

        var january = MonthLines(forecast, 2027, 1);
        Assert.Equal(900m, january.Sum(line => line.Amount));
        Assert.DoesNotContain(january, line => line.IsProposal);
        Assert.Contains(january, line => line.ContractId == signed.Id);
    }

    [Fact]
    public void ALaterHotelContractReplacesTheExpiredHotelContractOnly()
    {
        var expiredHotels = QuarterlyContract(900m, new DateOnly(2027, 1, 1), new DateOnly(2026, 12, 31));
        expiredHotels.ContractName = "2026 hotels";
        expiredHotels.ContractRoutes = [HotelRoute(7, 900m)];

        var replacement = QuarterlyContract(1000m, new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31));
        replacement.Id = 8;
        replacement.ContractName = "2027 hotels";
        replacement.ContractStartDate = new DateOnly(2027, 1, 1);
        replacement.ContractRoutes = [HotelRoute(7, 1000m)];

        var expiredRestAreas = QuarterlyContract(400m, new DateOnly(2027, 1, 1), new DateOnly(2026, 12, 31));
        expiredRestAreas.Id = 4;
        expiredRestAreas.ContractName = "2026 rest areas";
        expiredRestAreas.ContractRoutes = [RestAreaRoute(9, 400m)];

        var forecast = BillingForecastCalculator.Build(
            [expiredHotels, replacement, expiredRestAreas],
            ForecastStart,
            12,
            2027,
            1,
            ignoreEndDate: true);

        var january = MonthLines(forecast, 2027, 1);
        Assert.DoesNotContain(january, line => line.ContractId == expiredHotels.Id);
        Assert.Contains(january, line => line.ContractId == replacement.Id && line.Amount == 1000m);
        Assert.Contains(january, line => line.ContractId == expiredRestAreas.Id && line.Amount == 400m);
    }

    [Fact]
    public void ALaterHotelContractOnDifferentRoutesDoesNotReplaceTheExpiredHotelContract()
    {
        var expiredHotels = QuarterlyContract(900m, new DateOnly(2027, 1, 1), new DateOnly(2026, 12, 31));
        expiredHotels.ContractName = "Louisville hotels";
        expiredHotels.ContractRoutes = [HotelRoute(7, 900m)];

        var otherHotels = QuarterlyContract(1000m, new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31));
        otherHotels.Id = 8;
        otherHotels.ContractName = "Lexington hotels";
        otherHotels.ContractStartDate = new DateOnly(2027, 1, 1);
        otherHotels.ContractRoutes = [HotelRoute(8, 1000m)];

        var forecast = BillingForecastCalculator.Build(
            [expiredHotels, otherHotels],
            ForecastStart,
            12,
            2027,
            1,
            ignoreEndDate: true);

        var january = MonthLines(forecast, 2027, 1);
        Assert.Contains(january, line => line.ContractId == expiredHotels.Id && line.Amount == 900m);
        Assert.Contains(january, line => line.ContractId == otherHotels.Id && line.Amount == 1000m);
    }

    [Fact]
    public void AnOpenEndedContractIsNotForecastOnceALaterCoveringContractIsInForce()
    {
        var predecessor = QuarterlyContract(600m, new DateOnly(2027, 1, 1), new DateOnly(2026, 12, 31));
        predecessor.ContractEndDate = null;
        predecessor.ContractName = "2026 hotels";
        predecessor.ContractStartDate = new DateOnly(2026, 1, 1);
        predecessor.ContractRoutes = [HotelRoute(7, 600m)];

        var successor = QuarterlyContract(600m, new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31));
        successor.Id = 8;
        successor.ContractName = "2027 hotels";
        successor.ContractStartDate = new DateOnly(2027, 1, 1);
        successor.ContractRoutes = [HotelRoute(7, 600m)];

        var forecast = BillingForecastCalculator.Build(
            [predecessor, successor],
            new DateOnly(2027, 1, 1),
            12,
            2027,
            1,
            ignoreEndDate: false);

        var january = MonthLines(forecast, 2027, 1);
        Assert.DoesNotContain(january, line => line.ContractId == predecessor.Id);
        Assert.Contains(january, line => line.ContractId == successor.Id && line.Amount == 600m);
        Assert.Equal(2400m, forecast.Sum(month => month.Amount));
    }

    [Fact]
    public void IgnoreEndDateRenewsAContractThatEndedBeforeTheForecastStart()
    {
        var contract = QuarterlyContract(900m, new DateOnly(2027, 1, 1), new DateOnly(2026, 12, 31));
        var forecastStart = new DateOnly(2027, 1, 1);

        var renewed = BillingForecastCalculator.Build(
            [contract], forecastStart, 12, 2027, 1, ignoreEndDate: true);
        var stopped = BillingForecastCalculator.Build(
            [contract], forecastStart, 12, 2027, 1, ignoreEndDate: false);

        Assert.Equal(0m, stopped.Sum(month => month.Amount));
        Assert.Equal(900m, Month(renewed, 2027, 1));
        Assert.Equal(3600m, renewed.Sum(month => month.Amount));
    }

    [Fact]
    public void StoredZeroAmountsStayZeroInTheForecast()
    {
        var contract = QuarterlyContract(0m, new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31));
        contract.ContractRoutes =
        [
            new CustomerContractRoute
            {
                RouteId = 7,
                BillingAmount = 0m,
                Route = new Route { Id = 7, RouteName = "Exit - Louisville", Price = 4960m }
            }
        ];

        var forecast = BillingForecastCalculator.Build(
            [contract], new DateOnly(2027, 1, 1), 12, 2027, 1, ignoreEndDate: false);

        Assert.Equal(0m, forecast.Sum(month => month.Amount));
        Assert.Equal(0m, AnnualBillingHelper.GetBillingAmount(contract.ContractRoutes.Single()));
    }

    [Fact]
    public void DiscountedStoredAmountsAreUsedUnchanged()
    {
        var contract = QuarterlyContract(180m, new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31));
        contract.ContractRoutes =
        [
            new CustomerContractRoute
            {
                RouteId = 7,
                BillingAmount = 180m,
                Route = new Route { Id = 7, RouteName = "Exit - Louisville", Price = 300m }
            }
        ];

        var forecast = BillingForecastCalculator.Build(
            [contract], new DateOnly(2027, 1, 1), 12, 2027, 1, ignoreEndDate: false);

        Assert.Equal(180m, Month(forecast, 2027, 1));
        Assert.Equal(720m, forecast.Sum(month => month.Amount));
    }

    static List<BillingForecastLine> MonthLines(IReadOnlyList<BillingMonthForecast> months, int year, int month) =>
        months.Single(m => m.Year == year && m.Month == month).Lines;

    static CustomerContractRoute HotelRoute(int routeId, decimal amount) =>
        new()
        {
            RouteId = routeId,
            BillingAmount = amount,
            Route = new Route { Id = routeId, RouteName = "Exit - Louisville" }
        };

    static CustomerContractRoute RestAreaRoute(int routeId, decimal amount) =>
        new()
        {
            RouteId = routeId,
            BillingAmount = amount,
            Route = new Route { Id = routeId, RouteName = "Rest Area - I-75" }
        };

    static IReadOnlyList<BillingMonthForecast> Forecast(CustomerContract contract, bool ignoreEndDate) =>
        BillingForecastCalculator.Build(
            [contract],
            ForecastStart,
            12,
            2027,
            1,
            ignoreEndDate: ignoreEndDate);

    static CustomerContract QuarterlyContract(decimal amount, DateOnly nextBill, DateOnly end) => new()
    {
        Id = 1,
        CustomerId = 1,
        ContractName = "Quarterly",
        Term = BillingFrequency.Quarterly,
        BillingMonthCount = 3,
        ServiceMonthMask = SubscribedMonths.AllMonthsMask,
        NextBillDate = nextBill,
        ContractEndDate = end,
        ContractRoutes = new List<CustomerContractRoute> { new() { BillingAmount = amount } }
    };
}
