using System.Globalization;
using AdRackHub.Data;
using AdRackHub.Models;
using AdRackHub.ViewModels;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace AdRackHub.Services;

public interface IDriverNotesIssueApi
{
    Task<AgentCallResult<DriverNotesPendingDto>> PendingAsync(CancellationToken cancellationToken);
    Task<AgentCallResult<DriverNotesPublishResultDto>> PublishSelectionAsync(bool selectAll, IReadOnlyCollection<string>? sent, IReadOnlyCollection<string>? ignored, string? publishedBy, string hubBase, CancellationToken cancellationToken);
    Task<AgentCallResult<DriverNotesRecentDto>> RecentAsync(int count, CancellationToken cancellationToken);
}

public class DriverNotesIssueService : IDriverNotesIssueApi
{
    private readonly ApplicationDbContext _context;
    private readonly DriverChangeReportService _changes;

    public DriverNotesIssueService(ApplicationDbContext context, DriverChangeReportService changes)
    {
        _context = context;
        _changes = changes;
    }

    public async Task<DriverNotesDraftPage> DraftAsync(CancellationToken cancellationToken)
    {
        var previous = await _context.DriverNoteIssues.AsNoTracking()
            .OrderByDescending(issue => issue.Id)
            .FirstOrDefaultAsync(cancellationToken);
        var after = previous?.CoveredThroughLogId ?? 0;
        var items = await BuildItemsAsync(after, previous?.PublishedAt, cancellationToken);
        var earlierRows = await _context.DriverNoteIssues.AsNoTracking()
            .OrderByDescending(issue => issue.PublishedAt)
            .Take(12)
            .Select(issue => new
            {
                issue.Id,
                issue.Title,
                issue.PublishedAt,
                Included = issue.Lines.Count(line => line.Included)
            })
            .ToListAsync(cancellationToken);

        return new DriverNotesDraftPage
        {
            CoveredThroughLogId = items.Count == 0 ? after : Math.Max(after, items.Max(item => item.ChangeLogId)),
            PreviousTitle = previous?.Title,
            PreviousPublishedOn = previous == null ? null : PublishedOn(previous.PublishedAt),
            PreviousIssueId = previous?.Id,
            Items = items.ToList(),
            EarlierNotes = earlierRows.Select(issue => new DriverNoteIssueSummary
            {
                Id = issue.Id,
                Title = issue.Title,
                PublishedOn = PublishedOn(issue.PublishedAt),
                IncludedCount = issue.Included
            }).ToList()
        };
    }

    public async Task<int> PublishAsync(
        IReadOnlyCollection<string> shownKeys,
        IReadOnlyCollection<string> includeKeys,
        string? publishedBy,
        CancellationToken cancellationToken)
    {
        var draft = await DraftAsync(cancellationToken);
        var shown = shownKeys.ToHashSet(StringComparer.Ordinal);
        var batch = draft.Items.Where(item => shown.Contains(item.Key)).ToList();
        if (batch.Count == 0)
            return 0;

        var included = includeKeys.ToHashSet(StringComparer.Ordinal);
        var publishedAt = DateTime.UtcNow;
        var issue = new DriverNoteIssue
        {
            PublishedAt = publishedAt,
            Title = "Driver notes " + PublishedOn(publishedAt),
            CoveredThroughLogId = Math.Max(draft.CoveredThroughLogId, batch.Max(item => item.ChangeLogId)),
            PublishedBy = string.IsNullOrWhiteSpace(publishedBy) ? null : publishedBy.Trim()
        };
        var order = 0;
        foreach (var item in batch)
        {
            issue.Lines.Add(new DriverNoteIssueLine
            {
                ChangeLogId = item.ChangeLogId,
                Included = included.Contains(item.Key),
                Routes = Trim(item.Routes, 300),
                DateText = Trim(item.Date, 20),
                Text = Trim(item.Text, 500),
                SortOrder = order++
            });
        }

        _context.DriverNoteIssues.Add(issue);
        await _context.SaveChangesAsync(cancellationToken);
        return issue.Id;
    }

    public async Task<AgentCallResult<DriverNotesPendingDto>> PendingAsync(CancellationToken cancellationToken)
    {
        var draft = await DraftAsync(cancellationToken);
        return AgentCallResult<DriverNotesPendingDto>.Ok(new DriverNotesPendingDto
        {
            Window = draft.PreviousPublishedOn == null ? "Last 4 weeks" : "Since " + draft.PreviousPublishedOn,
            PreviousTitle = draft.PreviousTitle,
            PreviousPublishedOn = draft.PreviousPublishedOn,
            Count = draft.Items.Count,
            Items = draft.Items
        });
    }

    public async Task<AgentCallResult<DriverNotesPublishResultDto>> PublishSelectionAsync(
        bool selectAll,
        IReadOnlyCollection<string>? sent,
        IReadOnlyCollection<string>? ignored,
        string? publishedBy,
        string hubBase,
        CancellationToken cancellationToken)
    {
        var draft = await DraftAsync(cancellationToken);
        var pending = draft.Items.Select(item => item.Key).ToHashSet(StringComparer.Ordinal);
        var sentKeys = (sent ?? Array.Empty<string>()).Where(key => !string.IsNullOrWhiteSpace(key)).Select(key => key.Trim()).ToList();
        var ignoredKeys = (ignored ?? Array.Empty<string>()).Where(key => !string.IsNullOrWhiteSpace(key)).Select(key => key.Trim()).ToList();
        var unknown = sentKeys.Concat(ignoredKeys).Where(key => !pending.Contains(key)).Distinct(StringComparer.Ordinal).ToList();
        if (unknown.Count > 0)
            return AgentCallResult<DriverNotesPublishResultDto>.Invalid(unknown.Select(key => "Not in the current list: " + key).ToList());

        var ignoredSet = ignoredKeys.ToHashSet(StringComparer.Ordinal);
        HashSet<string> sentSet;
        if (selectAll)
            sentSet = pending.Where(key => !ignoredSet.Contains(key)).ToHashSet(StringComparer.Ordinal);
        else
            sentSet = sentKeys.Where(key => !ignoredSet.Contains(key)).ToHashSet(StringComparer.Ordinal);

        var shown = sentSet.Concat(ignoredSet).ToList();
        if (shown.Count == 0)
            return AgentCallResult<DriverNotesPublishResultDto>.Invalid(["Choose sent or ignored items, or select all."]);

        var id = await PublishAsync(shown, sentSet, publishedBy, cancellationToken);
        var document = await GetAsync(id, cancellationToken);
        return AgentCallResult<DriverNotesPublishResultDto>.Ok(new DriverNotesPublishResultDto
        {
            IssueId = id,
            Title = document?.Title ?? "",
            Sent = sentSet.Count,
            Ignored = ignoredSet.Count,
            HubUrl = hubBase.TrimEnd('/') + "/DriverNotes/Issue/" + id.ToString(CultureInfo.InvariantCulture)
        });
    }

    public async Task<AgentCallResult<DriverNotesRecentDto>> RecentAsync(int count, CancellationToken cancellationToken)
    {
        var take = Math.Clamp(count, 1, 4);
        var ids = await _context.DriverNoteIssues.AsNoTracking()
            .OrderByDescending(issue => issue.PublishedAt)
            .ThenByDescending(issue => issue.Id)
            .Take(take)
            .Select(issue => issue.Id)
            .ToListAsync(cancellationToken);
        ids.Reverse();
        var updates = new List<DriverNoteDocumentPage>();
        foreach (var id in ids)
        {
            var document = await GetAsync(id, cancellationToken);
            if (document != null)
                updates.Add(document);
        }

        return AgentCallResult<DriverNotesRecentDto>.Ok(new DriverNotesRecentDto
        {
            Count = updates.Count,
            Updates = updates
        });
    }

    private async Task<List<DriverNoteCandidate>> BuildItemsAsync(int afterLogId, DateTime? publishedAt, CancellationToken cancellationToken)
    {
        var floor = DateOnly.FromDateTime(DateTime.Today).AddDays(-27);
        var logged = (await _changes.CandidatesAfterAsync(afterLogId, cancellationToken)).ToList();
        if (publishedAt == null)
        {
            logged = logged
                .Where(item => DateOnly.FromDateTime(ParseDate(item.Date)) >= floor && ParseDate(item.Date) != DateTime.MaxValue)
                .ToList();
        }
        var loggedInventoryIds = await LoggedRecordIdsAsync(afterLogId, ChangeTypes.Inventory, cancellationToken);
        var loggedNoteIds = await LoggedRecordIdsAsync(afterLogId, ChangeTypes.BrochuresNeeded, cancellationToken);
        var dated = await DatedCandidatesAsync(publishedAt, floor, loggedInventoryIds, loggedNoteIds, cancellationToken);
        return logged.Concat(dated)
            .OrderBy(item => item.Routes, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => ParseDate(item.Date))
            .ThenBy(item => item.Text, StringComparer.Ordinal)
            .ToList();
    }

    private async Task<HashSet<int>> LoggedRecordIdsAsync(int afterLogId, string changeType, CancellationToken cancellationToken)
    {
        var ids = await _context.ChangeLogs.AsNoTracking()
            .Where(log => log.Id > afterLogId && log.ChangeType == changeType)
            .Select(log => log.RecordId)
            .ToListAsync(cancellationToken);
        var parsed = new HashSet<int>();
        foreach (var id in ids)
        {
            if (int.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
                parsed.Add(value);
        }
        return parsed;
    }

    private async Task<List<DriverNoteCandidate>> DatedCandidatesAsync(
        DateTime? publishedAt,
        DateOnly floor,
        HashSet<int> skipInventoryIds,
        HashSet<int> skipNoteIds,
        CancellationToken cancellationToken)
    {
        var monthStartUtc = floor.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var receipts = _context.CustomerBrochureInventories.AsNoTracking()
            .Include(row => row.Customer)
            .Where(row => row.Kind == BrochureInventoryKind.Received && row.Quantity > 0);
        receipts = publishedAt == null
            ? receipts.Where(row => row.InventoryDate >= floor || row.CreatedAt >= monthStartUtc)
            : receipts.Where(row => row.CreatedAt > publishedAt);
        var receiptRows = await receipts.ToListAsync(cancellationToken);

        var notes = _context.CustomerNotes.AsNoTracking()
            .Include(note => note.Customer)
            .Where(note => note.Kind == CustomerNoteKind.BrochuresNeeded);
        notes = publishedAt == null
            ? notes.Where(note => note.CreatedAt >= monthStartUtc.AddDays(-1))
            : notes.Where(note => note.CreatedAt > publishedAt);
        var noteRows = await notes.ToListAsync(cancellationToken);
        if (publishedAt == null)
            noteRows = noteRows.Where(note => BrochureReceiptActivityService.OpenedOn(note.CreatedAt) >= floor).ToList();

        var customerIds = receiptRows.Select(row => row.CustomerId)
            .Concat(noteRows.Select(note => note.CustomerId))
            .Distinct()
            .ToList();
        var routesByCustomer = customerIds.Count == 0
            ? new Dictionary<int, List<string>>()
            : (await _context.CustomerRoutes.AsNoTracking()
                .Where(link => customerIds.Contains(link.CustomerId))
                .Select(link => new { link.CustomerId, link.Route.RouteName })
                .ToListAsync(cancellationToken))
                .GroupBy(link => link.CustomerId)
                .ToDictionary(
                    group => group.Key,
                    group => group.Select(link => link.RouteName)
                        .Where(name => !string.IsNullOrWhiteSpace(name))
                        .Distinct()
                        .OrderBy(name => name)
                        .ToList());

        var items = new List<DriverNoteCandidate>();
        foreach (var receipt in receiptRows)
        {
            if (skipInventoryIds.Contains(receipt.Id))
                continue;
            AddForEachRoute(
                items,
                routesByCustomer,
                receipt.CustomerId,
                "inventory:" + receipt.Id.ToString(CultureInfo.InvariantCulture),
                receipt.InventoryDate.ToString("M/d/yyyy", CultureInfo.InvariantCulture),
                $"{receipt.Customer.CustomerName} received {receipt.Quantity.ToString(CultureInfo.InvariantCulture)} brochures");
        }

        foreach (var note in noteRows)
        {
            if (skipNoteIds.Contains(note.Id))
                continue;
            var body = string.IsNullOrWhiteSpace(note.Body) ? "" : ": " + note.Body.Replace('\r', ' ').Replace('\n', ' ').Trim();
            AddForEachRoute(
                items,
                routesByCustomer,
                note.CustomerId,
                "note:" + note.Id.ToString(CultureInfo.InvariantCulture),
                BrochureReceiptActivityService.OpenedOn(note.CreatedAt).ToString("M/d/yyyy", CultureInfo.InvariantCulture),
                $"{note.Customer.CustomerName} needs brochures{body}");
        }

        return items;
    }

    private static void AddForEachRoute(
        List<DriverNoteCandidate> items,
        IReadOnlyDictionary<int, List<string>> routesByCustomer,
        int customerId,
        string keyPrefix,
        string date,
        string text)
    {
        var names = routesByCustomer.GetValueOrDefault(customerId);
        if (names == null || names.Count == 0)
            names = ["No route"];
        foreach (var name in names)
        {
            items.Add(new DriverNoteCandidate
            {
                Key = keyPrefix + ":" + name,
                Date = date,
                Routes = name,
                Text = text
            });
        }
    }

    private static DateTime ParseDate(string value)
        => DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) ? parsed : DateTime.MaxValue;

    public async Task<DriverNoteDocumentPage?> GetAsync(int id, CancellationToken cancellationToken)
    {
        var issue = await _context.DriverNoteIssues.AsNoTracking()
            .Include(row => row.Lines)
            .FirstOrDefaultAsync(row => row.Id == id, cancellationToken);
        if (issue == null)
            return null;

        var previous = await _context.DriverNoteIssues.AsNoTracking()
            .Where(row => row.Id < issue.Id)
            .OrderByDescending(row => row.Id)
            .Select(row => row.PublishedAt)
            .FirstOrDefaultAsync(cancellationToken);

        return new DriverNoteDocumentPage
        {
            Id = issue.Id,
            Title = issue.Title,
            PublishedOn = PublishedOn(issue.PublishedAt),
            Since = previous == default ? null : PublishedOn(previous),
            Sections = issue.Lines
                .Where(line => line.Included)
                .GroupBy(line => line.Routes)
                .OrderBy(group => group.Key)
                .Select(group => new DriverNoteDocumentSection
                {
                    RouteName = group.Key,
                    Lines = group
                        .OrderBy(line => line.SortOrder)
                        .Select(line => new DriverChangeLine { Date = line.DateText, Text = line.Text })
                        .ToList()
                })
                .ToList()
        };
    }

    public async Task<byte[]?> PdfAsync(int id, CancellationToken cancellationToken)
    {
        var document = await GetAsync(id, cancellationToken);
        if (document == null)
            return null;
        return RenderPdf(document);
    }

    private static byte[] RenderPdf(DriverNoteDocumentPage document)
    {
        QuestPDF.Settings.License = LicenseType.Community;
        return Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.Letter);
                page.Margin(48);
                page.DefaultTextStyle(text => text.FontFamily("Courier New").FontSize(12).FontColor(Colors.Black));
                page.Header().Column(header =>
                {
                    header.Item().Text(document.Title).Bold().FontSize(18);
                    header.Item().Text(document.Since == null
                        ? document.PublishedOn
                        : $"Since {document.Since}").FontSize(11);
                });
                page.Content().PaddingTop(16).Column(column =>
                {
                    if (document.Sections.Count == 0)
                    {
                        column.Item().Text("No changes in this note.");
                        return;
                    }

                    foreach (var section in document.Sections)
                    {
                        column.Item().PaddingTop(10).Text(section.RouteName).Bold().FontSize(14);
                        foreach (var line in section.Lines)
                            column.Item().PaddingTop(4).Text($"{line.Date}  {line.Text}");
                    }
                });
            });
        }).GeneratePdf();
    }

    private static string PublishedOn(DateTime publishedAt)
    {
        var utc = publishedAt.Kind == DateTimeKind.Utc ? publishedAt : DateTime.SpecifyKind(publishedAt, DateTimeKind.Utc);
        var eastern = TimeZoneInfo.ConvertTimeFromUtc(utc, Eastern());
        return eastern.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture);
    }

    private static TimeZoneInfo Eastern()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
        }
    }

    private static string Trim(string value, int max)
        => value.Length <= max ? value : value[..max];
}
