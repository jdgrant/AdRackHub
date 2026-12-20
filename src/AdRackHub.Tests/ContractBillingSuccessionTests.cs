using AdRackHub.Models;
using Xunit;

namespace AdRackHub.Tests;

public class ContractBillingSuccessionTests
{
    [Fact]
    public void CoveringSuccessorRequiresSharedRoutes()
    {
        var predecessor = Contract(1, 7, end: new DateOnly(2026, 12, 31));
        var otherRoute = Contract(2, 8, start: new DateOnly(2027, 1, 1), end: new DateOnly(2027, 12, 31));

        Assert.False(ContractBillingSuccession.IsCoveringSuccessor(predecessor, otherRoute));
        Assert.False(ContractBillingSuccession.HasCoveringSuccessor(predecessor, [predecessor, otherRoute]));
    }

    [Fact]
    public void OpenEndedPredecessorIsReplacedByALaterCoveringContract()
    {
        var predecessor = Contract(141, 7, start: new DateOnly(2027, 1, 1));
        var successor = Contract(1277, 7, start: new DateOnly(2027, 1, 1), end: new DateOnly(2027, 12, 31));

        Assert.True(ContractBillingSuccession.IsCoveringSuccessor(predecessor, successor));
        Assert.True(ContractBillingSuccession.IsSupersededOn(predecessor, [predecessor, successor], new DateOnly(2027, 1, 1)));
        Assert.False(ContractBillingSuccession.IsSupersededOn(successor, [predecessor, successor], new DateOnly(2027, 1, 1)));
    }

    [Fact]
    public void HotelAndRestAreaContractsStayIndependent()
    {
        var hotels = Contract(1, 7, end: new DateOnly(2026, 12, 31));
        var restAreas = Contract(2, 9, start: new DateOnly(2027, 1, 1), end: new DateOnly(2027, 12, 31));

        Assert.False(ContractBillingSuccession.IsCoveringSuccessor(hotels, restAreas));
    }

    static CustomerContract Contract(
        int id,
        int routeId,
        DateOnly? start = null,
        DateOnly? end = null) => new()
    {
        Id = id,
        CustomerId = 1,
        ContractName = $"Contract {id}",
        ContractStartDate = start,
        ContractEndDate = end,
        NextBillDate = start ?? new DateOnly(2027, 1, 1),
        ContractRoutes = [new CustomerContractRoute { RouteId = routeId, BillingAmount = 100m }]
    };
}
