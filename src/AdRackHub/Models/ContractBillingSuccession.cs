namespace AdRackHub.Models;

/// <summary>
/// A later signed contract replaces an earlier one only when it covers the
/// earlier contract's routes. Hotel and rest-area agreements, and agreements
/// on different routes, stay independent. Customer ID alone is never enough.
/// </summary>
public static class ContractBillingSuccession
{
    public static bool HasCoveringSuccessor(CustomerContract contract, IReadOnlyList<CustomerContract> contracts) =>
        contracts.Any(other => IsCoveringSuccessor(contract, other));

    public static bool IsSupersededOn(
        CustomerContract contract,
        IReadOnlyList<CustomerContract> contracts,
        DateOnly billDate) =>
        contracts.Any(other => IsCoveringSuccessor(contract, other) && IsInForceOn(other, billDate));

    public static bool IsCoveringSuccessor(CustomerContract predecessor, CustomerContract candidate)
    {
        if (candidate.Id == predecessor.Id || candidate.IsProposal || predecessor.IsProposal)
            return false;
        if (candidate.CustomerId != predecessor.CustomerId)
            return false;
        if (!CoversRoutes(predecessor, candidate))
            return false;

        var candidateBegin = BeginDate(candidate);
        if (predecessor.ContractEndDate is DateOnly end)
            return candidateBegin is DateOnly begins && begins > end;

        if (candidate.Id <= predecessor.Id)
            return false;

        var predecessorBegin = BeginDate(predecessor);
        if (candidateBegin is DateOnly candidateStart
            && predecessorBegin is DateOnly predecessorStart
            && candidateStart < predecessorStart)
            return false;

        return true;
    }

    static bool IsInForceOn(CustomerContract contract, DateOnly billDate)
    {
        if (contract.IsProposal || !contract.ContractRoutes.Any())
            return false;

        var periodStart = new DateOnly(billDate.Year, billDate.Month, 1);
        var periodEnd = new DateOnly(billDate.Year, billDate.Month, DateTime.DaysInMonth(billDate.Year, billDate.Month));
        if (contract.ContractStartDate is DateOnly start && start > periodEnd)
            return false;
        if (contract.ContractEndDate is DateOnly end && end < periodStart)
            return false;
        return true;
    }

    static bool CoversRoutes(CustomerContract predecessor, CustomerContract candidate)
    {
        var predecessorRoutes = predecessor.ContractRoutes.Select(route => route.RouteId).ToHashSet();
        if (predecessorRoutes.Count == 0)
            return false;

        var candidateRoutes = candidate.ContractRoutes.Select(route => route.RouteId).ToHashSet();
        return predecessorRoutes.All(candidateRoutes.Contains);
    }

    static DateOnly? BeginDate(CustomerContract contract) =>
        contract.ContractStartDate ?? contract.NextBillDate;
}
