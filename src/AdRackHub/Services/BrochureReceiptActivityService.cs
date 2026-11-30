using System.Globalization;
using AdRackHub.Data;
using AdRackHub.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace AdRackHub.Services;

public class BrochureReceiptActivityService
{
    public const string PreviewNote =
        "Read-only. These open Brochures Needed requests were opened on or before a positive receipt. Nothing was changed.";

    private static readonly TimeZoneInfo Eastern = ResolveEastern();

    private readonly ApplicationDbContext _context;

    public BrochureReceiptActivityService(ApplicationDbContext context)
    {
        _context = context;
    }

    public static bool IsQualifyingReceipt(BrochureInventoryKind kind, int quantity) =>
        kind == BrochureInventoryKind.Received && quantity > 0;

    public static DateOnly OpenedOn(DateTime createdAt)
    {
        var utc = createdAt.Kind switch
        {
            DateTimeKind.Utc => createdAt,
            DateTimeKind.Local => createdAt.ToUniversalTime(),
            _ => DateTime.SpecifyKind(createdAt, DateTimeKind.Utc)
        };
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, Eastern));
    }

    public static string HistoryMarker(int receiptId) => $"brochure receipt #{receiptId} dated";

    public static string AppendClosedMessage(string message, int closed)
    {
        if (closed <= 0)
            return message;
        var noun = closed == 1 ? "request" : "requests";
        return $"{message} Marked {closed} Brochures Needed {noun} done.";
    }

    public async Task<int> SaveAndCloseAsync(
        IReadOnlyCollection<CustomerBrochureInventory> receipts,
        string? closedBy,
        CancellationToken cancellationToken = default)
    {
        if (!_context.Database.IsRelational())
            return await SaveAndCloseCoreAsync(receipts, closedBy, cancellationToken);

        var strategy = _context.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            await using IDbContextTransaction transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
            var closed = await SaveAndCloseCoreAsync(receipts, closedBy, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return closed;
        });
    }

    public async Task<IReadOnlyList<BrochureReceiptMatchItem>> PreviewAsync(
        string hubBase,
        CancellationToken cancellationToken = default)
    {
        var notes = await _context.CustomerNotes
            .AsNoTracking()
            .Include(note => note.Customer)
            .Where(note => note.Kind == CustomerNoteKind.BrochuresNeeded
                && (note.Status == CustomerNoteStatus.New || note.Status == CustomerNoteStatus.Working))
            .OrderBy(note => note.CreatedAt)
            .ThenBy(note => note.Id)
            .ToListAsync(cancellationToken);
        if (notes.Count == 0)
            return Array.Empty<BrochureReceiptMatchItem>();

        var customerIds = notes.Select(note => note.CustomerId).Distinct().ToList();
        var receipts = await _context.CustomerBrochureInventories
            .AsNoTracking()
            .Where(inventory => customerIds.Contains(inventory.CustomerId)
                && inventory.Kind == BrochureInventoryKind.Received
                && inventory.Quantity > 0)
            .ToListAsync(cancellationToken);

        var hub = hubBase.TrimEnd('/');
        var matches = new List<BrochureReceiptMatchItem>();
        foreach (var note in notes)
        {
            var opened = OpenedOn(note.CreatedAt);
            var covering = receipts
                .Where(receipt => receipt.CustomerId == note.CustomerId && opened <= receipt.InventoryDate)
                .OrderBy(receipt => receipt.InventoryDate)
                .ThenBy(receipt => receipt.Id)
                .Select(receipt => new BrochureReceiptMatchReceipt
                {
                    InventoryId = receipt.Id,
                    InventoryDate = receipt.InventoryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    Quantity = receipt.Quantity,
                    HubUrl = $"{hub}/Customers/Details/{receipt.CustomerId}?tab=brochures"
                })
                .ToList();
            if (covering.Count == 0)
                continue;

            matches.Add(new BrochureReceiptMatchItem
            {
                ActivityId = note.Id,
                CustomerId = note.CustomerId,
                CustomerName = note.Customer.CustomerName,
                Status = note.Status.ToString(),
                Body = note.Body,
                OpenedOn = opened.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                HubUrl = $"{hub}/Customers/Details/{note.CustomerId}?tab=activity",
                Receipts = covering
            });
        }

        return matches;
    }

    private async Task<int> SaveAndCloseCoreAsync(
        IReadOnlyCollection<CustomerBrochureInventory> receipts,
        string? closedBy,
        CancellationToken cancellationToken)
    {
        await _context.SaveChangesAsync(cancellationToken);
        var closed = await CloseForReceiptsAsync(receipts, closedBy, cancellationToken);
        if (_context.ChangeTracker.HasChanges())
            await _context.SaveChangesAsync(cancellationToken);
        return closed;
    }

    private async Task<int> CloseForReceiptsAsync(
        IReadOnlyCollection<CustomerBrochureInventory> receipts,
        string? closedBy,
        CancellationToken cancellationToken)
    {
        var qualifying = receipts
            .Where(receipt => receipt.Id > 0 && IsQualifyingReceipt(receipt.Kind, receipt.Quantity))
            .GroupBy(receipt => receipt.Id)
            .Select(group => group.First())
            .ToList();
        if (qualifying.Count == 0)
            return 0;

        var customerIds = qualifying.Select(receipt => receipt.CustomerId).Distinct().ToList();
        var notes = await _context.CustomerNotes
            .Include(note => note.SubNotes)
            .Where(note => customerIds.Contains(note.CustomerId)
                && note.Kind == CustomerNoteKind.BrochuresNeeded
                && (note.Status == CustomerNoteStatus.New || note.Status == CustomerNoteStatus.Working))
            .ToListAsync(cancellationToken);

        var actor = string.IsNullOrWhiteSpace(closedBy) ? null : closedBy.Trim();
        if (actor is { Length: > 100 })
            actor = actor[..100];

        var closed = 0;
        foreach (var note in notes)
        {
            var opened = OpenedOn(note.CreatedAt);
            var match = qualifying
                .Where(receipt => receipt.CustomerId == note.CustomerId && opened <= receipt.InventoryDate)
                .OrderBy(receipt => receipt.InventoryDate)
                .ThenBy(receipt => receipt.Id)
                .FirstOrDefault();
            if (match == null)
                continue;

            note.Status = CustomerNoteStatus.Done;
            var marker = HistoryMarker(match.Id);
            var alreadyRecorded = note.SubNotes.Any(subNote =>
                subNote.Body.Contains(marker, StringComparison.Ordinal));
            if (!alreadyRecorded)
            {
                note.SubNotes.Add(new CustomerNoteSubNote
                {
                    Body = $"Closed by {marker} {match.InventoryDate:yyyy-MM-dd} ({match.Quantity.ToString(CultureInfo.InvariantCulture)}).",
                    CreatedAt = DateTime.UtcNow,
                    CreatedBy = actor
                });
            }

            closed++;
        }

        return closed;
    }

    private static TimeZoneInfo ResolveEastern()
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
}

public sealed class BrochureReceiptMatchPreviewDto
{
    public string Note { get; set; } = BrochureReceiptActivityService.PreviewNote;
    public int RecordsChanged { get; set; }
    public int Total { get; set; }
    public List<BrochureReceiptMatchItem> Items { get; set; } = new();
}

public sealed class BrochureReceiptMatchItem
{
    public int ActivityId { get; set; }
    public int CustomerId { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public string OpenedOn { get; set; } = string.Empty;
    public string HubUrl { get; set; } = string.Empty;
    public List<BrochureReceiptMatchReceipt> Receipts { get; set; } = new();
}

public sealed class BrochureReceiptMatchReceipt
{
    public int InventoryId { get; set; }
    public string InventoryDate { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public string HubUrl { get; set; } = string.Empty;
}
