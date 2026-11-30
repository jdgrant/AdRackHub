using System.Globalization;
using AdRackHub.Data;
using AdRackHub.Models;
using Microsoft.EntityFrameworkCore;

namespace AdRackHub.Services;

public interface IRoutePeriodReportApi
{
    Task<AgentCallResult<RoutePeriodReportDto>> BuildAsync(
        string? ending,
        int? weeks,
        string? product,
        int? routeId,
        string hubBase,
        CancellationToken cancellationToken);

    Task<AgentCallResult<BrochureReceiptMatchPreviewDto>> PreviewMatchesAsync(
        string hubBase,
        CancellationToken cancellationToken);
}

public class RoutePeriodReportService : IRoutePeriodReportApi
{
    public const string ContractAuditGap =
        "Contract start, end, and name changes are logged when they are saved. Older contract edits were not recorded. Dated contract rows are the current start, end, and next bill dates in this window, plus imported contract history lines whose start or end falls in this window.";

    public const string DriverNoteGap =
        "Driver note changes are logged when they are saved. Older note edits were not recorded. Driver notes in this report are the current text on each contract.";

    public const string StopChangeGap =
        "Stop additions and removals are logged when they are saved. Older stop changes were not recorded.";

    private readonly ApplicationDbContext _context;
    private readonly BrochureReceiptActivityService _receipts;

    public RoutePeriodReportService(ApplicationDbContext context, BrochureReceiptActivityService receipts)
    {
        _context = context;
        _receipts = receipts;
    }

    public async Task<AgentCallResult<BrochureReceiptMatchPreviewDto>> PreviewMatchesAsync(
        string hubBase,
        CancellationToken cancellationToken)
    {
        var items = await _receipts.PreviewAsync(hubBase, cancellationToken);
        return AgentCallResult<BrochureReceiptMatchPreviewDto>.Ok(new BrochureReceiptMatchPreviewDto
        {
            Note = BrochureReceiptActivityService.PreviewNote,
            RecordsChanged = 0,
            Total = items.Count,
            Items = items.ToList()
        });
    }

    public async Task<AgentCallResult<RoutePeriodReportDto>> BuildAsync(
        string? ending,
        int? weeks,
        string? product,
        int? routeId,
        string hubBase,
        CancellationToken cancellationToken)
    {
        if (!TryParseWindow(ending, weeks, out var from, out var to, out var weekCount, out var windowError))
            return AgentCallResult<RoutePeriodReportDto>.Invalid([windowError!]);
        if (!TryParseProduct(product, out var productFilter, out var productError))
            return AgentCallResult<RoutePeriodReportDto>.Invalid([productError!]);

        if (routeId is int selectedRouteId)
        {
            var selected = await _context.Routes.AsNoTracking()
                .FirstOrDefaultAsync(route => route.Id == selectedRouteId, cancellationToken);
            if (selected == null)
                return AgentCallResult<RoutePeriodReportDto>.Missing("No route has that id.");
            if (productFilter is RouteProduct wanted && wanted != selected.Product)
            {
                return AgentCallResult<RoutePeriodReportDto>.Invalid(
                    [$"That route is {RouteProductHelper.Label(selected.Product)}."]);
            }
        }

        var hub = hubBase.TrimEnd('/');
        var loadedAssignments = await _context.CustomerRoutes.AsNoTracking()
            .Select(assignment => new
            {
                assignment.Id,
                assignment.CustomerId,
                assignment.RouteId,
                assignment.Route.RouteName,
                assignment.Status
            })
            .ToListAsync(cancellationToken);
        var assignmentRows = loadedAssignments
            .Select(assignment => new AssignmentRow(
                assignment.Id,
                assignment.CustomerId,
                assignment.RouteId,
                assignment.RouteName,
                assignment.Status.ToString()))
            .ToList();
        var assignmentsByCustomer = assignmentRows
            .GroupBy(row => row.CustomerId)
            .ToDictionary(
                group => group.Key,
                group => group.Select(row => ToAssignment(row, hub)).ToList());

        var includeStopChanges = productFilter != RouteProduct.RestArea;
        var report = new RoutePeriodReportDto
        {
            From = FormatDay(from),
            To = FormatDay(to),
            Weeks = weekCount,
            Product = productFilter is RouteProduct selectedProduct ? RouteProductHelper.Label(selectedProduct) : "all",
            RouteId = routeId,
            ReadOnly = true,
            NotRecorded =
            [
                ContractAuditGap,
                DriverNoteGap,
                StopChangeGap
            ],
            IncludeStopChanges = includeStopChanges,
            StopChangesAvailable = includeStopChanges,
            StopChangesNote = includeStopChanges
                ? StopChangeGap
                : "Rest Area reports do not include stop changes.",
            StopChanges = includeStopChanges
                ? await LoadStopChangesAsync(from, to, productFilter, routeId, hub, cancellationToken)
                : [],
            Receipts = await LoadReceiptsAsync(from, to, productFilter, routeId, assignmentsByCustomer, hub, cancellationToken),
            OpenBrochureRequests = await LoadOpenRequestsAsync(productFilter, routeId, assignmentsByCustomer, hub, cancellationToken),
            ContractDates = await LoadContractDatesAsync(from, to, productFilter, routeId, assignmentsByCustomer, hub, cancellationToken),
            ContractHistory = await LoadContractHistoryAsync(from, to, productFilter, routeId, hub, cancellationToken),
            DriverNotes = await LoadDriverNotesAsync(productFilter, routeId, assignmentsByCustomer, hub, cancellationToken)
        };
        return AgentCallResult<RoutePeriodReportDto>.Ok(report);
    }

    private async Task<List<RoutePeriodReceiptDto>> LoadReceiptsAsync(
        DateOnly from,
        DateOnly to,
        RouteProduct? product,
        int? routeId,
        IReadOnlyDictionary<int, List<RouteAssignmentDto>> assignmentsByCustomer,
        string hub,
        CancellationToken cancellationToken)
    {
        var receipts = await _context.CustomerBrochureInventories.AsNoTracking()
            .Include(inventory => inventory.Customer)
            .Where(inventory => inventory.Kind == BrochureInventoryKind.Received
                && inventory.InventoryDate >= from
                && inventory.InventoryDate <= to)
            .OrderBy(inventory => inventory.InventoryDate)
            .ThenBy(inventory => inventory.Id)
            .ToListAsync(cancellationToken);

        return receipts
            .Select(inventory => new RoutePeriodReceiptDto
            {
                InventoryId = inventory.Id,
                CustomerId = inventory.CustomerId,
                CustomerName = inventory.Customer.CustomerName,
                BrochureCode = inventory.Customer.BrochureCode,
                InventoryDate = FormatDay(inventory.InventoryDate),
                Quantity = inventory.Quantity,
                Cases = inventory.Cases,
                CaseCount = inventory.CaseCount,
                Notes = inventory.Notes,
                CreatedAt = FormatTimestamp(inventory.CreatedAt),
                CreatedBy = inventory.CreatedBy,
                HubUrl = $"{hub}/Customers/Details/{inventory.CustomerId}?tab=brochures",
                RouteAssignments = AssignmentsFor(assignmentsByCustomer, inventory.CustomerId)
            })
            .Where(row => InScope(row.RouteAssignments, product, routeId))
            .ToList();
    }

    private async Task<List<RoutePeriodActivityDto>> LoadOpenRequestsAsync(
        RouteProduct? product,
        int? routeId,
        IReadOnlyDictionary<int, List<RouteAssignmentDto>> assignmentsByCustomer,
        string hub,
        CancellationToken cancellationToken)
    {
        var notes = await _context.CustomerNotes.AsNoTracking()
            .Include(note => note.Customer)
            .Where(note => note.Kind == CustomerNoteKind.BrochuresNeeded
                && (note.Status == CustomerNoteStatus.New || note.Status == CustomerNoteStatus.Working))
            .OrderBy(note => note.CreatedAt)
            .ThenBy(note => note.Id)
            .ToListAsync(cancellationToken);

        return notes
            .Select(note => new RoutePeriodActivityDto
            {
                ActivityId = note.Id,
                CustomerId = note.CustomerId,
                CustomerName = note.Customer.CustomerName,
                Status = note.Status.ToString(),
                Body = note.Body,
                OpenedOn = FormatDay(BrochureReceiptActivityService.OpenedOn(note.CreatedAt)),
                DueDate = note.DueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                CreatedBy = note.CreatedBy,
                HubUrl = $"{hub}/Customers/Details/{note.CustomerId}?tab=activity",
                RouteAssignments = AssignmentsFor(assignmentsByCustomer, note.CustomerId)
            })
            .Where(row => InScope(row.RouteAssignments, product, routeId))
            .ToList();
    }

    private async Task<List<RoutePeriodContractDateDto>> LoadContractDatesAsync(
        DateOnly from,
        DateOnly to,
        RouteProduct? product,
        int? routeId,
        IReadOnlyDictionary<int, List<RouteAssignmentDto>> assignmentsByCustomer,
        string hub,
        CancellationToken cancellationToken)
    {
        var contracts = await _context.CustomerContracts.AsNoTracking()
            .Include(contract => contract.Customer)
            .Include(contract => contract.ContractRoutes)
                .ThenInclude(link => link.Route)
            .Where(contract =>
                (contract.ContractStartDate >= from && contract.ContractStartDate <= to)
                || (contract.ContractEndDate >= from && contract.ContractEndDate <= to)
                || (contract.NextBillDate >= from && contract.NextBillDate <= to))
            .ToListAsync(cancellationToken);

        var rows = new List<RoutePeriodContractDateDto>();
        foreach (var contract in contracts.OrderBy(contract => contract.Customer.CustomerName).ThenBy(contract => contract.Id))
        {
            var dates = new List<string>();
            if (InWindow(contract.ContractStartDate, from, to))
                dates.Add("start");
            if (InWindow(contract.ContractEndDate, from, to))
                dates.Add("end");
            if (InWindow(contract.NextBillDate, from, to))
                dates.Add("nextBill");
            var contractRoutes = ContractRoutesFor(contract, hub);
            var assignments = AssignmentsFor(assignmentsByCustomer, contract.CustomerId);
            if (!ContractInScope(contractRoutes, assignments, product, routeId))
                continue;

            rows.Add(new RoutePeriodContractDateDto
            {
                ContractId = contract.Id,
                ContractName = contract.ContractName,
                CustomerId = contract.CustomerId,
                CustomerName = contract.Customer.CustomerName,
                DatesInWindow = dates,
                ContractStartDate = FormatDay(contract.ContractStartDate),
                ContractEndDate = FormatDay(contract.ContractEndDate),
                NextBillDate = FormatDay(contract.NextBillDate),
                HubUrl = $"{hub}/CustomerContracts/Edit/{contract.Id}",
                CustomerHubUrl = $"{hub}/Customers/Details/{contract.CustomerId}?tab=contracts",
                ContractRoutes = contractRoutes,
                RouteAssignments = assignments
            });
        }

        return rows;
    }

    private async Task<List<RoutePeriodContractHistoryDto>> LoadContractHistoryAsync(
        DateOnly from,
        DateOnly to,
        RouteProduct? product,
        int? routeId,
        string hub,
        CancellationToken cancellationToken)
    {
        var lines = await _context.ContractHistoryLines.AsNoTracking()
            .Include(line => line.Route)
            .Where(line =>
                (line.StartDate >= from && line.StartDate <= to)
                || (line.EndDate >= from && line.EndDate <= to))
            .OrderBy(line => line.StartDate)
            .ThenBy(line => line.Id)
            .ToListAsync(cancellationToken);

        return lines
            .Where(line => HistoryInScope(line, product, routeId))
            .Select(line => new RoutePeriodContractHistoryDto
            {
                HistoryLineId = line.Id,
                ContractName = line.ContractName,
                CustomerId = line.CustomerId,
                CustomerName = line.HubName,
                RouteId = line.RouteId,
                RouteName = line.RouteName ?? line.Route?.RouteName,
                Product = HistoryProductLabel(line),
                StartDate = FormatDay(line.StartDate),
                EndDate = FormatDay(line.EndDate),
                MonthlyAmount = line.MonthlyAmount,
                CustomerHubUrl = line.CustomerId is int customerId
                    ? $"{hub}/Customers/Details/{customerId}?tab=contracts"
                    : null,
                RouteHubUrl = line.RouteId is int historyRouteId
                    ? $"{hub}/Routes/Details/{historyRouteId}"
                    : null
            })
            .ToList();
    }

    private async Task<List<RoutePeriodDriverNoteDto>> LoadDriverNotesAsync(
        RouteProduct? product,
        int? routeId,
        IReadOnlyDictionary<int, List<RouteAssignmentDto>> assignmentsByCustomer,
        string hub,
        CancellationToken cancellationToken)
    {
        var contracts = await _context.CustomerContracts.AsNoTracking()
            .Include(contract => contract.Customer)
            .Include(contract => contract.ContractRoutes)
                .ThenInclude(link => link.Route)
            .Where(contract => contract.DriversNotes != null && contract.DriversNotes != "")
            .ToListAsync(cancellationToken);

        var rows = new List<RoutePeriodDriverNoteDto>();
        foreach (var contract in contracts.OrderBy(contract => contract.Customer.CustomerName).ThenBy(contract => contract.Id))
        {
            var note = WarehouseLocation.NullIfEmpty(contract.DriversNotes);
            if (note == null)
                continue;
            var contractRoutes = ContractRoutesFor(contract, hub);
            var assignments = AssignmentsFor(assignmentsByCustomer, contract.CustomerId);
            if (!ContractInScope(contractRoutes, assignments, product, routeId))
                continue;

            rows.Add(new RoutePeriodDriverNoteDto
            {
                ContractId = contract.Id,
                ContractName = contract.ContractName,
                CustomerId = contract.CustomerId,
                CustomerName = contract.Customer.CustomerName,
                DriversNotes = note,
                RecordedAt = null,
                HubUrl = $"{hub}/CustomerContracts/Edit/{contract.Id}",
                CustomerHubUrl = $"{hub}/Customers/Details/{contract.CustomerId}?tab=contracts",
                ContractRoutes = contractRoutes,
                RouteAssignments = assignments
            });
        }

        return rows;
    }

    private static List<RouteAssignmentDto> AssignmentsFor(
        IReadOnlyDictionary<int, List<RouteAssignmentDto>> assignmentsByCustomer,
        int customerId) =>
        assignmentsByCustomer.TryGetValue(customerId, out var rows)
            ? rows
            : new List<RouteAssignmentDto>();

    private static List<RouteContractLinkDto> ContractRoutesFor(CustomerContract contract, string hub) =>
        contract.ContractRoutes
            .OrderBy(link => link.Route.RouteName)
            .ThenBy(link => link.Id)
            .Select(link => new RouteContractLinkDto
            {
                ContractRouteId = link.Id,
                RouteId = link.RouteId,
                RouteName = link.Route.RouteName,
                Product = RouteProductHelper.Label(link.Route.Product),
                RouteHubUrl = $"{hub}/Routes/Details/{link.RouteId}"
            })
            .ToList();

    private static RouteAssignmentDto ToAssignment(AssignmentRow row, string hub) => new()
    {
        CustomerRouteId = row.CustomerRouteId,
        CustomerId = row.CustomerId,
        RouteId = row.RouteId,
        RouteName = row.RouteName,
        Product = RouteProductHelper.Label(RouteProductHelper.FromRouteName(row.RouteName)),
        Status = row.Status,
        HubUrl = $"{hub}/CustomerRoutes/Edit/{row.CustomerRouteId}",
        RouteHubUrl = $"{hub}/Routes/Details/{row.RouteId}"
    };

    private static bool InScope(IReadOnlyList<RouteAssignmentDto> rows, RouteProduct? product, int? routeId)
    {
        if (product == null && routeId == null)
            return true;
        var label = product is RouteProduct selected ? RouteProductHelper.Label(selected) : null;
        return rows.Any(row =>
            (routeId == null || row.RouteId == routeId)
            && (label == null || row.Product == label));
    }

    private static bool ContractInScope(
        IReadOnlyList<RouteContractLinkDto> contractRoutes,
        IReadOnlyList<RouteAssignmentDto> assignments,
        RouteProduct? product,
        int? routeId)
    {
        if (contractRoutes.Count == 0)
            return InScope(assignments, product, routeId);
        if (product == null && routeId == null)
            return true;
        var label = product is RouteProduct selected ? RouteProductHelper.Label(selected) : null;
        return contractRoutes.Any(row =>
            (routeId == null || row.RouteId == routeId)
            && (label == null || row.Product == label));
    }

    private static bool HistoryInScope(ContractHistoryLine line, RouteProduct? product, int? routeId)
    {
        if (routeId is int id && line.RouteId != id)
            return false;
        if (product == null)
            return true;
        return ResolveHistoryProduct(line) == product;
    }

    private static RouteProduct? ResolveHistoryProduct(ContractHistoryLine line)
    {
        if (!string.IsNullOrWhiteSpace(line.RouteName) || line.Route != null)
            return RouteProductHelper.FromRouteName(line.RouteName ?? line.Route?.RouteName);
        var text = line.Product?.Trim();
        if (string.IsNullOrEmpty(text))
            return null;
        if (text.Contains("Rest", StringComparison.OrdinalIgnoreCase))
            return RouteProduct.RestArea;
        if (text.Contains("Exit", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Hotel", StringComparison.OrdinalIgnoreCase))
            return RouteProduct.Exits;
        return null;
    }

    private static string? HistoryProductLabel(ContractHistoryLine line) =>
        ResolveHistoryProduct(line) is RouteProduct product ? RouteProductHelper.Label(product) : line.Product;

    private static bool InWindow(DateOnly? day, DateOnly from, DateOnly to) =>
        day is DateOnly value && value >= from && value <= to;

    private static bool TryParseWindow(
        string? ending,
        int? weeks,
        out DateOnly from,
        out DateOnly to,
        out int weekCount,
        out string? error)
    {
        to = DateOnly.FromDateTime(DateTime.Today);
        if (!string.IsNullOrWhiteSpace(ending) && !DateOnly.TryParse(ending.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out to))
        {
            from = default;
            weekCount = 0;
            error = "ending must be yyyy-MM-dd.";
            return false;
        }

        weekCount = weeks ?? 4;
        if (weekCount < 1 || weekCount > 52)
        {
            from = default;
            error = "weeks must be from 1 to 52.";
            return false;
        }

        from = to.AddDays(-(weekCount * 7 - 1));
        error = null;
        return true;
    }

    private static bool TryParseProduct(string? product, out RouteProduct? filter, out string? error)
    {
        filter = null;
        error = null;
        if (string.IsNullOrWhiteSpace(product) || product.Trim().Equals("all", StringComparison.OrdinalIgnoreCase))
            return true;

        var text = product.Trim();
        if (text.Equals("Exits", StringComparison.OrdinalIgnoreCase)
            || text.Equals("Exit", StringComparison.OrdinalIgnoreCase))
        {
            filter = RouteProduct.Exits;
            return true;
        }

        if (text.Equals("RestArea", StringComparison.OrdinalIgnoreCase)
            || text.Equals("Rest Area", StringComparison.OrdinalIgnoreCase))
        {
            filter = RouteProduct.RestArea;
            return true;
        }

        error = "product must be Exits, RestArea, or all.";
        return false;
    }

    private static string FormatDay(DateOnly day) =>
        day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string? FormatDay(DateOnly? day) =>
        day?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string FormatTimestamp(DateTime value)
    {
        var utc = value.Kind == DateTimeKind.Local
            ? value.ToUniversalTime()
            : DateTime.SpecifyKind(value, DateTimeKind.Utc);
        return utc.ToString("o", CultureInfo.InvariantCulture);
    }

    private async Task<List<RouteStopChangeDto>> LoadStopChangesAsync(
        DateOnly from,
        DateOnly to,
        RouteProduct? product,
        int? routeId,
        string hub,
        CancellationToken cancellationToken)
    {
        var fromUtc = from.AddDays(-1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var toUtc = to.AddDays(2).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var logs = await _context.ChangeLogs.AsNoTracking()
            .Where(log => (log.ChangeType == ChangeTypes.Stop || log.ChangeType == ChangeTypes.StopAssignment)
                && (log.Action == ChangeActions.Insert || log.Action == ChangeActions.Delete)
                && log.ChangedAt >= fromUtc
                && log.ChangedAt < toUtc)
            .OrderBy(log => log.ChangedAt)
            .ThenBy(log => log.Id)
            .ToListAsync(cancellationToken);
        var routeNames = await _context.Routes.AsNoTracking()
            .ToDictionaryAsync(route => route.Id, route => route.RouteName, cancellationToken);

        var changes = new List<RouteStopChangeDto>();
        foreach (var log in logs)
        {
            var day = BrochureReceiptActivityService.OpenedOn(log.ChangedAt);
            if (day < from || day > to || log.RouteId is not int loggedRouteId)
                continue;
            if (routeId is int only && loggedRouteId != only)
                continue;
            if (!routeNames.TryGetValue(loggedRouteId, out var routeName))
                continue;
            var routeProduct = RouteProductHelper.FromRouteName(routeName);
            if (routeProduct == RouteProduct.RestArea)
                continue;
            if (product is RouteProduct wanted && routeProduct != wanted)
                continue;

            changes.Add(new RouteStopChangeDto
            {
                CustomerRouteId = log.CustomerRouteId ?? 0,
                RouteId = loggedRouteId,
                StopId = log.StopId ?? 0,
                Change = log.Action == ChangeActions.Delete ? "removed" : "added",
                ChangedOn = FormatDay(day),
                HubUrl = log.CustomerRouteId is int assignmentId
                    ? $"{hub}/CustomerRoutes/Edit/{assignmentId}"
                    : $"{hub}/Routes/Details/{loggedRouteId}"
            });
        }

        return changes;
    }

    private sealed record AssignmentRow(
        int CustomerRouteId,
        int CustomerId,
        int RouteId,
        string RouteName,
        string Status);
}

public sealed class RoutePeriodReportDto
{
    public string From { get; set; } = string.Empty;
    public string To { get; set; } = string.Empty;
    public int Weeks { get; set; }
    public string Product { get; set; } = "all";
    public int? RouteId { get; set; }
    public bool ReadOnly { get; set; } = true;
    public List<string> NotRecorded { get; set; } = new();
    public bool IncludeStopChanges { get; set; }
    public bool StopChangesAvailable { get; set; }
    public string StopChangesNote { get; set; } = string.Empty;
    public List<RouteStopChangeDto> StopChanges { get; set; } = new();
    public List<RoutePeriodReceiptDto> Receipts { get; set; } = new();
    public List<RoutePeriodActivityDto> OpenBrochureRequests { get; set; } = new();
    public List<RoutePeriodContractDateDto> ContractDates { get; set; } = new();
    public List<RoutePeriodContractHistoryDto> ContractHistory { get; set; } = new();
    public List<RoutePeriodDriverNoteDto> DriverNotes { get; set; } = new();
}

public sealed class RouteAssignmentDto
{
    public int CustomerRouteId { get; set; }
    public int CustomerId { get; set; }
    public int RouteId { get; set; }
    public string RouteName { get; set; } = string.Empty;
    public string Product { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string HubUrl { get; set; } = string.Empty;
    public string RouteHubUrl { get; set; } = string.Empty;
}

public sealed class RouteContractLinkDto
{
    public int ContractRouteId { get; set; }
    public int RouteId { get; set; }
    public string RouteName { get; set; } = string.Empty;
    public string Product { get; set; } = string.Empty;
    public string RouteHubUrl { get; set; } = string.Empty;
}

public sealed class RoutePeriodReceiptDto
{
    public int InventoryId { get; set; }
    public int CustomerId { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public string? BrochureCode { get; set; }
    public string InventoryDate { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public decimal? Cases { get; set; }
    public int? CaseCount { get; set; }
    public string? Notes { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string? CreatedBy { get; set; }
    public string HubUrl { get; set; } = string.Empty;
    public List<RouteAssignmentDto> RouteAssignments { get; set; } = new();
}

public sealed class RoutePeriodActivityDto
{
    public int ActivityId { get; set; }
    public int CustomerId { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public string OpenedOn { get; set; } = string.Empty;
    public string? DueDate { get; set; }
    public string? CreatedBy { get; set; }
    public string HubUrl { get; set; } = string.Empty;
    public List<RouteAssignmentDto> RouteAssignments { get; set; } = new();
}

public sealed class RoutePeriodContractDateDto
{
    public int ContractId { get; set; }
    public string ContractName { get; set; } = string.Empty;
    public int CustomerId { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public List<string> DatesInWindow { get; set; } = new();
    public string? ContractStartDate { get; set; }
    public string? ContractEndDate { get; set; }
    public string? NextBillDate { get; set; }
    public string HubUrl { get; set; } = string.Empty;
    public string CustomerHubUrl { get; set; } = string.Empty;
    public List<RouteContractLinkDto> ContractRoutes { get; set; } = new();
    public List<RouteAssignmentDto> RouteAssignments { get; set; } = new();
}

public sealed class RoutePeriodContractHistoryDto
{
    public int HistoryLineId { get; set; }
    public string ContractName { get; set; } = string.Empty;
    public int? CustomerId { get; set; }
    public string? CustomerName { get; set; }
    public int? RouteId { get; set; }
    public string? RouteName { get; set; }
    public string? Product { get; set; }
    public string? StartDate { get; set; }
    public string? EndDate { get; set; }
    public decimal? MonthlyAmount { get; set; }
    public string? CustomerHubUrl { get; set; }
    public string? RouteHubUrl { get; set; }
}

public sealed class RoutePeriodDriverNoteDto
{
    public int ContractId { get; set; }
    public string ContractName { get; set; } = string.Empty;
    public int CustomerId { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public string DriversNotes { get; set; } = string.Empty;
    public string? RecordedAt { get; set; }
    public string HubUrl { get; set; } = string.Empty;
    public string CustomerHubUrl { get; set; } = string.Empty;
    public List<RouteContractLinkDto> ContractRoutes { get; set; } = new();
    public List<RouteAssignmentDto> RouteAssignments { get; set; } = new();
}

public sealed class RouteStopChangeDto
{
    public int CustomerRouteId { get; set; }
    public int RouteId { get; set; }
    public int StopId { get; set; }
    public string Change { get; set; } = string.Empty;
    public string? ChangedOn { get; set; }
    public string? HubUrl { get; set; }
}
