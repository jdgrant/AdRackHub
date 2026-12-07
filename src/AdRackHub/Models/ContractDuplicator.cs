using System.Text.RegularExpressions;

namespace AdRackHub.Models;

public static class ContractDuplicator
{
    private static readonly Regex YearInName = new(@"\b(?:19|20)\d{2}\b", RegexOptions.Compiled);

    /// <summary>
    /// A proposal copies as a proposal and a contract copies as a contract.
    /// Every other field matches the source. Only the start and end dates change.
    /// A year written in the contract name is advanced separately.
    /// </summary>
    public static CustomerContract Copy(CustomerContract source, string contractName, DateOnly? start, DateOnly? end) =>
        new()
        {
            CustomerId = source.CustomerId,
            ContractName = contractName,
            Term = source.Term,
            BillingMonthCount = source.BillingMonthCount,
            ServiceMonthMask = source.ServiceMonthMask,
            AdvertisingSpaces = source.AdvertisingSpaces > 0 ? source.AdvertisingSpaces : 1,
            IsProposal = source.IsProposal,
            Notes = source.Notes,
            InvoiceNotes = source.InvoiceNotes,
            DriversNotes = source.DriversNotes,
            EmbedContract = source.EmbedContract,
            EmbeddedContract = source.EmbeddedContract,
            ContractStartDate = start,
            ContractEndDate = end,
            BillingAnchorMonth = source.BillingAnchorMonth,
            NextBillDate = source.NextBillDate
        };

    /// <summary>
    /// Moves each 4-digit year in a contract name forward one year.
    /// A name with no year is unchanged.
    /// </summary>
    public static string AdvanceNameYear(string? contractName)
    {
        if (string.IsNullOrWhiteSpace(contractName))
            return (contractName ?? string.Empty).Trim();

        return YearInName.Replace(contractName.Trim(), match =>
            (int.Parse(match.Value) + 1).ToString());
    }
}
