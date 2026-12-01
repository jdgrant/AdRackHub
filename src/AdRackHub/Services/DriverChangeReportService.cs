using System.Globalization;
using AdRackHub.Data;
using AdRackHub.Models;
using AdRackHub.ViewModels;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace AdRackHub.Services;

public interface IDriverChangeReportApi
{
    Task<AgentCallResult<DriverChangeReport>> BuildForAgentAsync(
        string? ending,
        int? weeks,
        string? product,
        int? routeId,
        CancellationToken cancellationToken);
}

public class DriverChangeReportService : IDriverChangeReportApi
{
    public const string HistoryNote =
        "This list starts when the Hub began recording changes. Older edits are not included.";

    private readonly ApplicationDbContext _context;

    public DriverChangeReportService(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<AgentCallResult<DriverChangeReport>> BuildForAgentAsync(
        string? ending,
        int? weeks,
        string? product,
        int? routeId,
        CancellationToken cancellationToken)
    {
        var report = await BuildAsync(ending, weeks, product, routeId, cancellationToken);
        if (!string.IsNullOrWhiteSpace(report.Error))
            return AgentCallResult<DriverChangeReport>.Invalid([report.Error]);
        return AgentCallResult<DriverChangeReport>.Ok(report);
    }

    public Task<DriverChangeReport> BuildAsync(
        string? ending,
        int? weeks,
        string? product,
        int? routeId,
        CancellationToken cancellationToken)
        => BuildAsync(ending, weeks, string.IsNullOrWhiteSpace(product) ? "Exits" : product, routeId, blankProductIsExits: true, cancellationToken);

    public async Task<byte[]> BuildPdfAsync(
        string? ending,
        int? weeks,
        string? product,
        int? routeId,
        CancellationToken cancellationToken)
    {
        var report = await BuildAsync(ending, weeks, product, routeId, cancellationToken);
        return RenderPdf(report);
    }

    private async Task<DriverChangeReport> BuildAsync(
        string? ending,
        int? weeks,
        string? product,
        int? routeId,
        bool blankProductIsExits,
        CancellationToken cancellationToken)
    {
        if (!TryParseWindow(ending, weeks, out var from, out var to, out var weekCount, out var windowError))
        {
            return new DriverChangeReport
            {
                Weeks = weeks ?? 4,
                Product = string.IsNullOrWhiteSpace(product) ? "Exits" : product!,
                RouteId = routeId,
                Error = windowError,
                Note = HistoryNote
            };
        }

        if (!TryParseProduct(product, blankProductIsExits, out var productFilter, out var productError))
        {
            return new DriverChangeReport
            {
                From = FormatDay(from),
                To = FormatDay(to),
                Weeks = weekCount,
                Product = product ?? "Exits",
                RouteId = routeId,
                Error = productError,
                Note = HistoryNote
            };
        }

        var routes = await _context.Routes.AsNoTracking().ToListAsync(cancellationToken);
        var routeById = routes.ToDictionary(route => route.Id);
        var options = routes
            .Where(route => productFilter == null || route.Product == productFilter)
            .OrderBy(route => route.RouteName)
            .Select(route => new DriverChangeRouteOption { Id = route.Id, Name = route.RouteName })
            .ToList();

        if (routeId is int selectedId && !routeById.ContainsKey(selectedId))
        {
            return new DriverChangeReport
            {
                From = FormatDay(from),
                To = FormatDay(to),
                Weeks = weekCount,
                Product = productFilter is RouteProduct selected ? RouteProductHelper.Label(selected) : "all",
                RouteId = routeId,
                Error = "No route has that id.",
                Note = HistoryNote,
                IncludesStopChanges = productFilter != RouteProduct.RestArea,
                RouteOptions = options
            };
        }

        var includeStops = productFilter != RouteProduct.RestArea;
        var fromUtc = from.AddDays(-1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var toUtc = to.AddDays(2).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var logs = await _context.ChangeLogs.AsNoTracking()
            .Where(log => log.ChangedAt >= fromUtc && log.ChangedAt < toUtc)
            .OrderBy(log => log.ChangedAt)
            .ThenBy(log => log.Id)
            .ToListAsync(cancellationToken);
        logs = logs
            .Where(log =>
            {
                var day = BrochureReceiptActivityService.OpenedOn(log.ChangedAt);
                return day >= from && day <= to;
            })
            .ToList();

        var customerIds = logs.Where(log => log.CustomerId is > 0).Select(log => log.CustomerId!.Value).Distinct().ToList();
        var stopIds = logs.Where(log => log.StopId is > 0).Select(log => log.StopId!.Value).Distinct().ToList();
        var contractIds = logs.Where(log => log.ContractId is > 0).Select(log => log.ContractId!.Value).Distinct().ToList();
        var customers = customerIds.Count == 0
            ? new Dictionary<int, string>()
            : await _context.Customers.AsNoTracking()
                .Where(customer => customerIds.Contains(customer.Id))
                .ToDictionaryAsync(customer => customer.Id, customer => customer.CustomerName, cancellationToken);
        var stops = await LoadStopsAsync(stopIds, cancellationToken);
        var contractRoutes = contractIds.Count == 0
            ? new Dictionary<int, List<int>>()
            : (await _context.CustomerContractRoutes.AsNoTracking()
                .Where(link => contractIds.Contains(link.CustomerContractId))
                .Select(link => new { link.CustomerContractId, link.RouteId })
                .ToListAsync(cancellationToken))
                .GroupBy(link => link.CustomerContractId)
                .ToDictionary(group => group.Key, group => group.Select(link => link.RouteId).Distinct().ToList());
        var customerRoutes = customerIds.Count == 0
            ? new Dictionary<int, List<int>>()
            : (await _context.CustomerRoutes.AsNoTracking()
                .Where(link => customerIds.Contains(link.CustomerId))
                .Select(link => new { link.CustomerId, link.RouteId })
                .ToListAsync(cancellationToken))
                .GroupBy(link => link.CustomerId)
                .ToDictionary(group => group.Key, group => group.Select(link => link.RouteId).Distinct().ToList());

        var inventoryIds = logs
            .Where(log => log.ChangeType == ChangeTypes.Inventory && int.TryParse(log.RecordId, out _))
            .Select(log => int.Parse(log.RecordId!, CultureInfo.InvariantCulture))
            .Distinct()
            .ToList();
        var inventories = inventoryIds.Count == 0
            ? new Dictionary<int, CustomerBrochureInventory>()
            : await _context.CustomerBrochureInventories.AsNoTracking()
                .Where(row => inventoryIds.Contains(row.Id))
                .ToDictionaryAsync(row => row.Id, cancellationToken);

        var drafts = new Dictionary<int, List<DraftLine>>();
        foreach (var log in logs)
        {
            foreach (var targetRouteId in RouteIdsFor(log, contractRoutes, customerRoutes, stops))
            {
                if (!routeById.TryGetValue(targetRouteId, out var route))
                    continue;
                if (productFilter is RouteProduct wanted && route.Product != wanted)
                    continue;
                if (routeId is int only && route.Id != only)
                    continue;
                if (!includeStops && log.ChangeType is ChangeTypes.Stop or ChangeTypes.StopAssignment)
                    continue;
                if (log.ChangeType == ChangeTypes.Stop
                    && log.Action == ChangeActions.Update
                    && log.StopId is int movedStopId
                    && logs.Any(other => other.Id != log.Id && other.ChangeType == ChangeTypes.Stop && other.Action == ChangeActions.Insert && other.StopId == movedStopId))
                    continue;

                var line = Describe(log, customers, stops, inventories);
                if (line == null)
                    continue;
                if (!drafts.TryGetValue(route.Id, out var list))
                {
                    list = new List<DraftLine>();
                    drafts[route.Id] = list;
                }
                list.Add(line);
            }
        }

        var sections = drafts
            .Select(pair =>
            {
                var kept = CollapseAllStops(pair.Value);
                return new DriverChangeRouteSection
                {
                    RouteId = pair.Key,
                    RouteName = routeById[pair.Key].RouteName,
                    Lines = kept
                        .OrderBy(line => line.Date)
                        .ThenBy(line => line.Text)
                        .Select(line => new DriverChangeLine
                        {
                            Date = line.Date.ToString("M/d/yyyy", CultureInfo.InvariantCulture),
                            Text = line.Text
                        })
                        .ToList()
                };
            })
            .OrderBy(section => section.RouteName)
            .ToList();

        return new DriverChangeReport
        {
            From = FormatDay(from),
            To = FormatDay(to),
            Weeks = weekCount,
            Product = productFilter is RouteProduct chosen ? RouteProductHelper.Label(chosen) : "all",
            RouteId = routeId,
            Note = HistoryNote,
            IncludesStopChanges = includeStops,
            RouteOptions = options,
            Routes = sections
        };
    }

    public async Task<IReadOnlyList<DriverNoteCandidate>> CandidatesAfterAsync(int afterLogId, CancellationToken cancellationToken)
    {
        var logs = await _context.ChangeLogs.AsNoTracking()
            .Where(log => log.Id > afterLogId)
            .OrderBy(log => log.ChangedAt)
            .ThenBy(log => log.Id)
            .ToListAsync(cancellationToken);
        if (logs.Count == 0)
            return Array.Empty<DriverNoteCandidate>();

        var routes = await _context.Routes.AsNoTracking().ToDictionaryAsync(route => route.Id, cancellationToken);
        var customerIds = logs.Where(log => log.CustomerId is > 0).Select(log => log.CustomerId!.Value).Distinct().ToList();
        var stopIds = logs.Where(log => log.StopId is > 0).Select(log => log.StopId!.Value).Distinct().ToList();
        var contractIds = logs.Where(log => log.ContractId is > 0).Select(log => log.ContractId!.Value).Distinct().ToList();
        var customers = customerIds.Count == 0
            ? new Dictionary<int, string>()
            : await _context.Customers.AsNoTracking()
                .Where(customer => customerIds.Contains(customer.Id))
                .ToDictionaryAsync(customer => customer.Id, customer => customer.CustomerName, cancellationToken);
        var stops = await LoadStopsAsync(stopIds, cancellationToken);
        var contractRoutes = contractIds.Count == 0
            ? new Dictionary<int, List<int>>()
            : (await _context.CustomerContractRoutes.AsNoTracking()
                .Where(link => contractIds.Contains(link.CustomerContractId))
                .Select(link => new { link.CustomerContractId, link.RouteId })
                .ToListAsync(cancellationToken))
                .GroupBy(link => link.CustomerContractId)
                .ToDictionary(group => group.Key, group => group.Select(link => link.RouteId).Distinct().ToList());
        var customerRoutes = customerIds.Count == 0
            ? new Dictionary<int, List<int>>()
            : (await _context.CustomerRoutes.AsNoTracking()
                .Where(link => customerIds.Contains(link.CustomerId))
                .Select(link => new { link.CustomerId, link.RouteId })
                .ToListAsync(cancellationToken))
                .GroupBy(link => link.CustomerId)
                .ToDictionary(group => group.Key, group => group.Select(link => link.RouteId).Distinct().ToList());
        var insertedStopIds = logs
            .Where(log => log.ChangeType == ChangeTypes.Stop && log.Action == ChangeActions.Insert && log.StopId is > 0)
            .Select(log => log.StopId!.Value)
            .ToHashSet();
        var inventoryIds = logs
            .Where(log => log.ChangeType == ChangeTypes.Inventory && int.TryParse(log.RecordId, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            .Select(log => int.Parse(log.RecordId!, CultureInfo.InvariantCulture))
            .Distinct()
            .ToList();
        var inventories = inventoryIds.Count == 0
            ? new Dictionary<int, CustomerBrochureInventory>()
            : await _context.CustomerBrochureInventories.AsNoTracking()
                .Where(row => inventoryIds.Contains(row.Id))
                .ToDictionaryAsync(row => row.Id, cancellationToken);

        var candidates = new List<DriverNoteCandidate>();
        foreach (var log in logs)
        {
            if (log.ChangeType == ChangeTypes.Stop
                && log.Action == ChangeActions.Update
                && log.StopId is int movedStopId
                && insertedStopIds.Contains(movedStopId))
                continue;
            var line = Describe(log, customers, stops, inventories);
            if (line == null)
                continue;
            var routeNames = RouteIdsFor(log, contractRoutes, customerRoutes, stops)
                .Where(routes.ContainsKey)
                .Select(id => routes[id].RouteName)
                .Distinct()
                .OrderBy(name => name)
                .ToList();
            if (routeNames.Count == 0)
                routeNames.Add("No route");
            foreach (var routeName in routeNames)
            {
                candidates.Add(new DriverNoteCandidate
                {
                    Key = "log:" + log.Id.ToString(CultureInfo.InvariantCulture) + ":" + routeName,
                    ChangeLogId = log.Id,
                    Date = line.Date.ToString("M/d/yyyy", CultureInfo.InvariantCulture),
                    Routes = routeName,
                    Text = line.Text
                });
            }
        }

        return candidates;
    }

    private async Task<Dictionary<int, StopPlace>> LoadStopsAsync(List<int> stopIds, CancellationToken cancellationToken)
    {
        if (stopIds.Count == 0)
            return new Dictionary<int, StopPlace>();
        return await _context.Stops.AsNoTracking()
            .Where(stop => stopIds.Contains(stop.Id))
            .ToDictionaryAsync(
                stop => stop.Id,
                stop => new StopPlace(stop.StopName, stop.City, stop.State, stop.RouteId),
                cancellationToken);
    }

    private static IEnumerable<int> RouteIdsFor(
        ChangeLog log,
        IReadOnlyDictionary<int, List<int>> contractRoutes,
        IReadOnlyDictionary<int, List<int>> customerRoutes,
        IReadOnlyDictionary<int, StopPlace> stops)
    {
        if (log.ChangeType is ChangeTypes.Stop or ChangeTypes.StopAssignment
            && log.StopId is int placedStopId
            && stops.TryGetValue(placedStopId, out var place))
        {
            return [place.RouteId];
        }

        if (log.ChangeType is ChangeTypes.Contract or ChangeTypes.DriverNote
            && log.ContractId is int contractId
            && contractRoutes.TryGetValue(contractId, out var fromContract)
            && fromContract.Count > 0)
        {
            return fromContract;
        }

        if (log.RouteId is int routeId)
            return [routeId];

        if (log.CustomerId is int customerId
            && customerRoutes.TryGetValue(customerId, out var fromCustomer)
            && fromCustomer.Count > 0)
        {
            return fromCustomer;
        }

        return [];
    }

    private static DraftLine? Describe(
        ChangeLog log,
        IReadOnlyDictionary<int, string> customers,
        IReadOnlyDictionary<int, StopPlace> stops,
        IReadOnlyDictionary<int, CustomerBrochureInventory> inventories)
    {
        var day = BrochureReceiptActivityService.OpenedOn(log.ChangedAt);
        var customer = CustomerName(customers, log.CustomerId);
        var stop = StopLabel(log.StopId is int stopId && stops.TryGetValue(stopId, out var place) ? place : null);

        switch (log.ChangeType)
        {
            case ChangeTypes.CustomerRoute when log.Action == ChangeActions.Insert:
                return Line(day, log.CustomerId, $"{customer} was added to this route");
            case ChangeTypes.CustomerRoute when log.Action == ChangeActions.Delete:
                return Line(day, log.CustomerId, $"{customer} was removed from this route");
            case ChangeTypes.CustomerRoute:
                return CustomerRouteUpdate(day, log, customer);
            case ChangeTypes.StopAssignment when log.Action == ChangeActions.Insert:
                return Line(day, log.CustomerId, $"{customer} added at {stop}", stopRemoval: false);
            case ChangeTypes.StopAssignment when log.Action == ChangeActions.Delete:
                return Line(day, log.CustomerId, $"{customer} removed from {stop}", stopRemoval: true);
            case ChangeTypes.Stop when log.Action == ChangeActions.Insert:
                return Line(day, null, $"Stop added: {stop}");
            case ChangeTypes.Stop when log.Action == ChangeActions.Update && TryChange(log.Detail, "RouteId", out _, out _):
                return Line(day, null, $"Stop moved: {stop}");
            case ChangeTypes.Stop when log.Action == ChangeActions.Delete:
                return Line(day, null, $"Stop removed: {stop}");
            case ChangeTypes.ContractRoute when log.Action == ChangeActions.Insert:
                return Line(day, log.CustomerId, $"{customer} contract added to this route");
            case ChangeTypes.ContractRoute when log.Action == ChangeActions.Delete:
                return Line(day, log.CustomerId, $"{customer} contract removed from this route");
            case ChangeTypes.DriverNote:
                return DriverNoteLine(day, log, customer);
            case ChangeTypes.Inventory:
                return InventoryLine(day, log, customer, inventories);
            case ChangeTypes.BrochuresNeeded when log.Action == ChangeActions.Insert:
                return BrochureRequestLine(day, log, customer);
            case ChangeTypes.Contract:
                return ContractLine(day, log, customer);
            default:
                return null;
        }
    }

    private static DraftLine? CustomerRouteUpdate(DateOnly day, ChangeLog log, string customer)
    {
        if (TryChange(log.Detail, "AllStops", out var fromStops, out var toStops) && toStops == "True" && fromStops != "True")
            return Line(day, log.CustomerId, $"{customer} now uses every stop on this route", allStops: true);
        if (TryChange(log.Detail, "AllStops", out _, out var selected) && selected == "False")
            return Line(day, log.CustomerId, $"{customer} now uses selected stops");
        if (TryChange(log.Detail, "Status", out _, out var status) && status == "Inactive")
            return Line(day, log.CustomerId, $"{customer} is inactive on this route");
        if (TryChange(log.Detail, "Status", out var previous, out var active) && active == "Active" && previous == "Inactive")
            return Line(day, log.CustomerId, $"{customer} is active on this route again");
        return null;
    }

    private static DraftLine? DriverNoteLine(DateOnly day, ChangeLog log, string customer)
    {
        var text = NoteTo(log.Detail);
        if (string.IsNullOrWhiteSpace(text))
            return Line(day, log.CustomerId, $"{customer}: driver note removed");
        return Line(day, log.CustomerId, $"{customer}: {text}");
    }

    private static DraftLine? InventoryLine(
        DateOnly day,
        ChangeLog log,
        string customer,
        IReadOnlyDictionary<int, CustomerBrochureInventory> inventories)
    {
        var kindToReceived = TryChange(log.Detail, "Kind", out _, out var kind) && kind == nameof(BrochureInventoryKind.Received);
        var insertedReceived = log.Action == ChangeActions.Insert && DetailContains(log.Detail, "Kind: Received");
        if (!kindToReceived && !insertedReceived)
            return null;

        var quantity = QuantityAfter(log.Detail);
        if (quantity is null
            && int.TryParse(log.RecordId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var inventoryId)
            && inventories.TryGetValue(inventoryId, out var inventory)
            && inventory.Kind == BrochureInventoryKind.Received)
        {
            quantity = inventory.Quantity;
        }

        if (quantity is not > 0)
            return null;
        return Line(day, log.CustomerId, $"{customer} received {quantity} brochures");
    }

    private static DraftLine? BrochureRequestLine(DateOnly day, ChangeLog log, string customer)
    {
        var body = ValueAfter(log.Detail, "Body");
        var text = string.IsNullOrWhiteSpace(body)
            ? $"{customer} needs brochures"
            : $"{customer} needs brochures: {body}";
        return Line(day, log.CustomerId, text);
    }

    private static DraftLine? ContractLine(DateOnly day, ChangeLog log, string customer)
    {
        var parts = new List<string>();
        if (TryChange(log.Detail, "ContractName", out _, out var name) && !string.IsNullOrWhiteSpace(name))
            parts.Add($"contract name is now {name}");
        if (TryChange(log.Detail, "ContractStartDate", out _, out var start) && !IsBlank(start))
            parts.Add($"contract starts {start}");
        if (TryChange(log.Detail, "ContractEndDate", out _, out var end))
            parts.Add(IsBlank(end) ? "contract end date was cleared" : $"contract ends {end}");
        if (parts.Count == 0)
            return null;
        return Line(day, log.CustomerId, $"{customer}: {string.Join("; ", parts)}");
    }

    private static List<DraftLine> CollapseAllStops(List<DraftLine> lines)
    {
        var covered = lines
            .Where(line => line.AllStops && line.CustomerId is int)
            .Select(line => (line.CustomerId!.Value, line.Date))
            .ToHashSet();
        if (covered.Count == 0)
            return lines;
        return lines
            .Where(line => !(line.StopRemoval && line.CustomerId is int id && covered.Contains((id, line.Date))))
            .ToList();
    }

    private static byte[] RenderPdf(DriverChangeReport report)
    {
        QuestPDF.Settings.License = LicenseType.Community;
        var sections = report.Routes;
        return Document.Create(container =>
        {
            if (!string.IsNullOrWhiteSpace(report.Error) || sections.Count == 0)
            {
                container.Page(page =>
                {
                    ComposePage(page, report, report.Product);
                    page.Content().PaddingTop(16).Text(text =>
                    {
                        text.DefaultTextStyle(style => style.FontSize(12));
                        text.Span(string.IsNullOrWhiteSpace(report.Error)
                            ? "No changes in this period."
                            : report.Error);
                    });
                });
                return;
            }

            foreach (var section in sections)
            {
                container.Page(page =>
                {
                    ComposePage(page, report, section.RouteName);
                    page.Content().PaddingTop(12).Column(column =>
                    {
                        foreach (var line in section.Lines)
                        {
                            column.Item().PaddingBottom(6).Text($"{line.Date}  {line.Text}").FontSize(12);
                        }
                    });
                });
            }
        }).GeneratePdf();
    }

    private static void ComposePage(PageDescriptor page, DriverChangeReport report, string title)
    {
        page.Size(PageSizes.Letter);
        page.Margin(48);
        page.DefaultTextStyle(text => text.FontFamily("Courier New").FontSize(11).FontColor(Colors.Black));
        page.Header().Column(header =>
        {
            header.Item().Text(title).Bold().FontSize(16);
            header.Item().Text($"Changes {report.From} through {report.To}").FontSize(11);
            header.Item().PaddingTop(4).Text(report.Note).FontSize(9).FontColor(Colors.Grey.Darken2);
        });
        page.Footer().AlignRight().Text(text =>
        {
            text.Span("Page ");
            text.CurrentPageNumber();
            text.Span(" of ");
            text.TotalPages();
        });
    }

    private static DraftLine Line(DateOnly day, int? customerId, string text, bool stopRemoval = false, bool allStops = false)
        => new()
        {
            Date = day,
            CustomerId = customerId,
            Text = text,
            StopRemoval = stopRemoval,
            AllStops = allStops
        };

    private static string StopLabel(StopPlace? stop)
    {
        if (stop == null || string.IsNullOrWhiteSpace(stop.Name))
            return "a stop";
        var place = string.Join(", ", new[] { stop.City, stop.State }.Where(part => !string.IsNullOrWhiteSpace(part)));
        return place.Length == 0 ? stop.Name : stop.Name + ", " + place;
    }

    private static string CustomerName(IReadOnlyDictionary<int, string> customers, int? customerId)
        => customerId is int id && customers.TryGetValue(id, out var name) && !string.IsNullOrWhiteSpace(name)
            ? name
            : "A customer";

    private static bool TryChange(string? detail, string field, out string from, out string to)
    {
        from = string.Empty;
        to = string.Empty;
        var line = FindLine(detail, field + ": ");
        if (line == null)
            return false;
        var arrow = line.IndexOf(" → ", StringComparison.Ordinal);
        if (arrow < 0)
        {
            to = line.Trim();
            return to.Length > 0;
        }

        from = line[..arrow].Trim();
        to = line[(arrow + 3)..].Trim();
        return !string.Equals(from, to, StringComparison.Ordinal);
    }

    private static string? ValueAfter(string? detail, string field)
    {
        if (!TryChange(detail, field, out _, out var to))
            return null;
        return to;
    }

    private static bool DetailContains(string? detail, string text)
        => detail?.Contains(text, StringComparison.Ordinal) == true;

    private static int? QuantityAfter(string? detail)
    {
        if (!TryChange(detail, "Quantity", out _, out var to))
            return null;
        return int.TryParse(to, NumberStyles.Integer, CultureInfo.InvariantCulture, out var quantity) ? quantity : null;
    }

    private static string? NoteTo(string? detail)
    {
        if (string.IsNullOrEmpty(detail))
            return null;
        foreach (var raw in detail.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("TO:", StringComparison.Ordinal))
                return line[3..].Trim();
        }
        return null;
    }

    private static string? FindLine(string? detail, string prefix)
    {
        if (string.IsNullOrEmpty(detail))
            return null;
        foreach (var raw in detail.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith(prefix, StringComparison.Ordinal))
                return line[prefix.Length..];
        }
        return null;
    }

    private static bool IsBlank(string value)
        => string.IsNullOrWhiteSpace(value) || value == "(blank)";

    private static bool TryParseWindow(
        string? ending,
        int? weeks,
        out DateOnly from,
        out DateOnly to,
        out int weekCount,
        out string? error)
    {
        to = DateOnly.FromDateTime(DateTime.Today);
        if (!string.IsNullOrWhiteSpace(ending)
            && !DateOnly.TryParse(ending.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out to))
        {
            from = default;
            weekCount = 0;
            error = "Ending date must be yyyy-MM-dd.";
            return false;
        }

        weekCount = weeks ?? 4;
        if (weekCount < 1 || weekCount > 52)
        {
            from = default;
            error = "Weeks must be from 1 to 52.";
            return false;
        }

        from = to.AddDays(-(weekCount * 7 - 1));
        error = null;
        return true;
    }

    private static bool TryParseProduct(
        string? product,
        bool blankProductIsExits,
        out RouteProduct? filter,
        out string? error)
    {
        filter = null;
        error = null;
        if (string.IsNullOrWhiteSpace(product))
        {
            if (blankProductIsExits)
                filter = RouteProduct.Exits;
            return true;
        }

        var text = product.Trim();
        if (text.Equals("all", StringComparison.OrdinalIgnoreCase))
            return true;
        if (text.Equals("Exits", StringComparison.OrdinalIgnoreCase) || text.Equals("Exit", StringComparison.OrdinalIgnoreCase))
        {
            filter = RouteProduct.Exits;
            return true;
        }
        if (text.Equals("RestArea", StringComparison.OrdinalIgnoreCase) || text.Equals("Rest Area", StringComparison.OrdinalIgnoreCase))
        {
            filter = RouteProduct.RestArea;
            return true;
        }

        error = "Product must be Exits, Rest Area, or all.";
        return false;
    }

    private static string FormatDay(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private sealed record StopPlace(string Name, string? City, string? State, int RouteId);

    private sealed class DraftLine
    {
        public DateOnly Date { get; init; }
        public int? CustomerId { get; init; }
        public string Text { get; init; } = string.Empty;
        public bool StopRemoval { get; init; }
        public bool AllStops { get; init; }
    }
}
