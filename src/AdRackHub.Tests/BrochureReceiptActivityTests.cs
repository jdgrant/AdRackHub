using AdRackHub.Data;
using AdRackHub.Models;
using AdRackHub.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AdRackHub.Tests;

public class BrochureReceiptActivityTests
{
    [Fact]
    public async Task IndividualReceiptClosesOpenBrochureRequestsOpenedOnOrBeforeThatDate()
    {
        await using var db = NewDb();
        var customerId = await AddCustomerAsync(db, "Riverside Museum");
        var otherId = await AddCustomerAsync(db, "Other Museum");
        var receiptDate = new DateOnly(2026, 11, 5);
        AddRequest(db, customerId, CustomerNoteStatus.New, Opened(2026, 11, 1), "early");
        AddRequest(db, customerId, CustomerNoteStatus.Working, Opened(2026, 11, 5), "same day");
        AddRequest(db, customerId, CustomerNoteStatus.Working, Opened(2026, 11, 6), "after");
        AddRequest(db, customerId, CustomerNoteStatus.Done, Opened(2026, 10, 1), "already done");
        db.CustomerNotes.Add(new CustomerNote
        {
            CustomerId = customerId,
            Kind = CustomerNoteKind.Task,
            Status = CustomerNoteStatus.New,
            Body = "Call the buyer",
            CreatedAt = Opened(2026, 10, 1)
        });
        AddRequest(db, otherId, CustomerNoteStatus.New, Opened(2026, 11, 1), "other customer");
        await db.SaveChangesAsync();

        var receipt = Receipt(customerId, receiptDate, 40);
        db.CustomerBrochureInventories.Add(receipt);
        var closed = await new BrochureReceiptActivityService(db).SaveAndCloseAsync(new[] { receipt }, "Ada Lovelace");

        Assert.Equal(2, closed);
        Assert.Equal(CustomerNoteStatus.Done, await StatusAsync(db, "early"));
        Assert.Equal(CustomerNoteStatus.Done, await StatusAsync(db, "same day"));
        Assert.Equal(CustomerNoteStatus.Working, await StatusAsync(db, "after"));
        Assert.Equal(CustomerNoteStatus.Done, await StatusAsync(db, "already done"));
        Assert.Equal(CustomerNoteStatus.New, await StatusAsync(db, "Call the buyer"));
        Assert.Equal(CustomerNoteStatus.New, await StatusAsync(db, "other customer"));

        var early = await db.CustomerNotes.Include(note => note.SubNotes).SingleAsync(note => note.Body == "early");
        var history = Assert.Single(early.SubNotes);
        Assert.Contains(BrochureReceiptActivityService.HistoryMarker(receipt.Id), history.Body);
        Assert.Contains("2026-11-05", history.Body);
        Assert.Contains("40", history.Body);
        Assert.Equal("Ada Lovelace", history.CreatedBy);
        Assert.Empty((await db.CustomerNotes.Include(note => note.SubNotes).SingleAsync(note => note.Body == "already done")).SubNotes);
    }

    [Fact]
    public async Task BulkReceiptsCloseEachCustomerUsingThatReceiptDate()
    {
        await using var db = NewDb();
        var firstId = await AddCustomerAsync(db, "First Museum");
        var secondId = await AddCustomerAsync(db, "Second Museum");
        var thirdId = await AddCustomerAsync(db, "Third Museum");
        AddRequest(db, firstId, CustomerNoteStatus.New, Opened(2026, 10, 15), "first early");
        AddRequest(db, firstId, CustomerNoteStatus.Working, Opened(2026, 11, 8), "first middle");
        db.CustomerNotes.Add(new CustomerNote
        {
            CustomerId = firstId,
            Kind = CustomerNoteKind.Note,
            Status = CustomerNoteStatus.New,
            Body = "plain note",
            CreatedAt = Opened(2026, 10, 1)
        });
        AddRequest(db, secondId, CustomerNoteStatus.Working, Opened(2026, 11, 2), "second request");
        AddRequest(db, thirdId, CustomerNoteStatus.New, Opened(2026, 11, 1), "third request");
        await db.SaveChangesAsync();

        var earlyReceipt = Receipt(firstId, new DateOnly(2026, 11, 1), 10);
        var laterReceipt = Receipt(firstId, new DateOnly(2026, 11, 10), 20);
        var secondReceipt = Receipt(secondId, new DateOnly(2026, 11, 5), 5);
        var count = Receipt(thirdId, new DateOnly(2026, 11, 5), 30, BrochureInventoryKind.Count);
        var zero = Receipt(thirdId, new DateOnly(2026, 11, 5), 0);
        db.CustomerBrochureInventories.AddRange(earlyReceipt, laterReceipt, secondReceipt, count, zero);

        var closed = await new BrochureReceiptActivityService(db).SaveAndCloseAsync(
            new[] { earlyReceipt, laterReceipt, secondReceipt, count, zero },
            "Warehouse");

        Assert.Equal(3, closed);
        Assert.Equal(CustomerNoteStatus.Done, await StatusAsync(db, "first early"));
        Assert.Equal(CustomerNoteStatus.Done, await StatusAsync(db, "first middle"));
        Assert.Equal(CustomerNoteStatus.Done, await StatusAsync(db, "second request"));
        Assert.Equal(CustomerNoteStatus.New, await StatusAsync(db, "third request"));
        Assert.Equal(CustomerNoteStatus.New, await StatusAsync(db, "plain note"));

        var earlyHistory = Assert.Single((await LoadAsync(db, "first early")).SubNotes);
        var middleHistory = Assert.Single((await LoadAsync(db, "first middle")).SubNotes);
        Assert.Contains(BrochureReceiptActivityService.HistoryMarker(earlyReceipt.Id), earlyHistory.Body);
        Assert.Contains(BrochureReceiptActivityService.HistoryMarker(laterReceipt.Id), middleHistory.Body);
        Assert.DoesNotContain(BrochureReceiptActivityService.HistoryMarker(earlyReceipt.Id), middleHistory.Body);
    }

    [Fact]
    public async Task CountAndZeroQuantityDoNotCloseRequests()
    {
        await using var db = NewDb();
        var customerId = await AddCustomerAsync(db, "Riverside Museum");
        AddRequest(db, customerId, CustomerNoteStatus.New, Opened(2026, 11, 1), "still needed");
        await db.SaveChangesAsync();

        var count = Receipt(customerId, new DateOnly(2026, 11, 5), 80, BrochureInventoryKind.Count);
        var zero = Receipt(customerId, new DateOnly(2026, 11, 6), 0);
        db.CustomerBrochureInventories.AddRange(count, zero);
        var closed = await new BrochureReceiptActivityService(db).SaveAndCloseAsync(new[] { count, zero }, "Ada");

        Assert.Equal(0, closed);
        Assert.Equal(CustomerNoteStatus.New, await StatusAsync(db, "still needed"));
        Assert.Empty(await db.CustomerNoteSubNotes.ToListAsync());
        Assert.Equal(2, await db.CustomerBrochureInventories.CountAsync());
    }

    [Fact]
    public async Task BackdatedReceiptDoesNotCloseANewerRequest()
    {
        await using var db = NewDb();
        var customerId = await AddCustomerAsync(db, "Riverside Museum");
        AddRequest(db, customerId, CustomerNoteStatus.New, Opened(2026, 11, 1), "already open");
        AddRequest(db, customerId, CustomerNoteStatus.Working, Opened(2026, 11, 4), "opened later");
        await db.SaveChangesAsync();

        var receipt = Receipt(customerId, new DateOnly(2026, 11, 2), 15);
        db.CustomerBrochureInventories.Add(receipt);
        var closed = await new BrochureReceiptActivityService(db).SaveAndCloseAsync(new[] { receipt }, "Ada");

        Assert.Equal(1, closed);
        Assert.Equal(CustomerNoteStatus.Done, await StatusAsync(db, "already open"));
        Assert.Equal(CustomerNoteStatus.Working, await StatusAsync(db, "opened later"));
        Assert.Empty((await LoadAsync(db, "opened later")).SubNotes);
    }

    [Fact]
    public async Task RepeatSaveDoesNotDuplicateHistoryOrCloseNewerRequests()
    {
        await using var db = NewDb();
        var customerId = await AddCustomerAsync(db, "Riverside Museum");
        AddRequest(db, customerId, CustomerNoteStatus.New, Opened(2026, 11, 1), "original");
        AddRequest(db, customerId, CustomerNoteStatus.New, Opened(2026, 11, 10), "opened after");
        await db.SaveChangesAsync();

        var receipt = Receipt(customerId, new DateOnly(2026, 11, 5), 8);
        db.CustomerBrochureInventories.Add(receipt);
        var service = new BrochureReceiptActivityService(db);
        Assert.Equal(1, await service.SaveAndCloseAsync(new[] { receipt }, "Ada"));
        Assert.Equal(0, await service.SaveAndCloseAsync(new[] { receipt }, "Ada"));

        var original = await LoadAsync(db, "original");
        Assert.Equal(CustomerNoteStatus.Done, original.Status);
        Assert.Single(original.SubNotes);
        Assert.Equal(CustomerNoteStatus.New, await StatusAsync(db, "opened after"));

        original.Status = CustomerNoteStatus.Working;
        await db.SaveChangesAsync();
        Assert.Equal(1, await service.SaveAndCloseAsync(new[] { receipt }, "Ada"));

        original = await LoadAsync(db, "original");
        Assert.Equal(CustomerNoteStatus.Done, original.Status);
        var history = Assert.Single(original.SubNotes);
        Assert.Contains(BrochureReceiptActivityService.HistoryMarker(receipt.Id), history.Body);
        Assert.Equal(CustomerNoteStatus.New, await StatusAsync(db, "opened after"));
    }

    [Fact]
    public async Task CorrectingACountToAReceiptClosesMatchingRequests()
    {
        await using var db = NewDb();
        var customerId = await AddCustomerAsync(db, "Riverside Museum");
        AddRequest(db, customerId, CustomerNoteStatus.Working, Opened(2026, 11, 3), "needed");
        AddRequest(db, customerId, CustomerNoteStatus.New, Opened(2026, 11, 20), "after the count date");
        await db.SaveChangesAsync();

        var inventory = Receipt(customerId, new DateOnly(2026, 11, 4), 25, BrochureInventoryKind.Count);
        db.CustomerBrochureInventories.Add(inventory);
        var service = new BrochureReceiptActivityService(db);
        Assert.Equal(0, await service.SaveAndCloseAsync(new[] { inventory }, "Ada"));
        Assert.Equal(CustomerNoteStatus.Working, await StatusAsync(db, "needed"));

        inventory.Kind = BrochureInventoryKind.Received;
        Assert.Equal(1, await service.SaveAndCloseAsync(new[] { inventory }, "Ada"));

        Assert.Equal(CustomerNoteStatus.Done, await StatusAsync(db, "needed"));
        Assert.Equal(CustomerNoteStatus.New, await StatusAsync(db, "after the count date"));
        var history = Assert.Single((await LoadAsync(db, "needed")).SubNotes);
        Assert.Contains(BrochureReceiptActivityService.HistoryMarker(inventory.Id), history.Body);
        Assert.Equal(BrochureInventoryKind.Received, (await db.CustomerBrochureInventories.SingleAsync()).Kind);
    }

    [Fact]
    public async Task PreviewListsOpenRequestsMatchedByLaterReceiptsWithoutChangingThem()
    {
        await using var db = NewDb();
        var customerId = await AddCustomerAsync(db, "Riverside Museum");
        var otherId = await AddCustomerAsync(db, "Other Museum");
        AddRequest(db, customerId, CustomerNoteStatus.New, Opened(2026, 11, 1), "covered");
        AddRequest(db, customerId, CustomerNoteStatus.Working, Opened(2026, 11, 5), "same day receipt");
        AddRequest(db, customerId, CustomerNoteStatus.New, Opened(2026, 11, 10), "too new");
        AddRequest(db, customerId, CustomerNoteStatus.Done, Opened(2026, 10, 1), "already done");
        db.CustomerNotes.Add(new CustomerNote
        {
            CustomerId = customerId,
            Kind = CustomerNoteKind.Task,
            Status = CustomerNoteStatus.New,
            Body = "task",
            CreatedAt = Opened(2026, 10, 1)
        });
        AddRequest(db, otherId, CustomerNoteStatus.Working, Opened(2026, 11, 1), "zero receipt");
        await db.SaveChangesAsync();

        db.CustomerBrochureInventories.AddRange(
            Receipt(customerId, new DateOnly(2026, 10, 1), 5),
            Receipt(customerId, new DateOnly(2026, 11, 5), 12),
            Receipt(customerId, new DateOnly(2026, 11, 20), 9, BrochureInventoryKind.Count),
            Receipt(otherId, new DateOnly(2026, 11, 20), 0));
        await db.SaveChangesAsync();

        var service = new BrochureReceiptActivityService(db);
        var report = new RoutePeriodReportService(db, service);
        var preview = await report.PreviewMatchesAsync("https://hub.ad-rack.net", CancellationToken.None);

        Assert.Equal(200, preview.StatusCode);
        Assert.Equal(0, preview.Body!.RecordsChanged);
        Assert.Equal(BrochureReceiptActivityService.PreviewNote, preview.Body.Note);
        Assert.Equal(2, preview.Body.Total);
        Assert.Contains(preview.Body.Items, item => item.Body == "covered" && item.Receipts.Any(receipt => receipt.InventoryDate == "2026-11-05" && receipt.Quantity == 12));
        Assert.Contains(preview.Body.Items, item => item.Body == "same day receipt" && item.HubUrl.Contains("/Customers/Details/"));
        Assert.DoesNotContain(preview.Body.Items, item => item.Body is "too new" or "already done" or "task" or "zero receipt");
        Assert.All(preview.Body.Items, item => Assert.Contains("tab=activity", item.HubUrl));

        Assert.Equal(CustomerNoteStatus.New, await StatusAsync(db, "covered"));
        Assert.Equal(CustomerNoteStatus.Working, await StatusAsync(db, "same day receipt"));
        Assert.Empty(await db.CustomerNoteSubNotes.ToListAsync());
    }

    private static void AddRequest(ApplicationDbContext db, int customerId, CustomerNoteStatus status, DateTime createdAt, string body)
    {
        db.CustomerNotes.Add(new CustomerNote
        {
            CustomerId = customerId,
            Kind = CustomerNoteKind.BrochuresNeeded,
            Status = status,
            Body = body,
            CreatedAt = createdAt
        });
    }

    private static CustomerBrochureInventory Receipt(
        int customerId,
        DateOnly date,
        int quantity,
        BrochureInventoryKind kind = BrochureInventoryKind.Received) => new()
    {
        CustomerId = customerId,
        Kind = kind,
        Quantity = quantity,
        InventoryDate = date,
        CreatedAt = Opened(date.Year, date.Month, date.Day)
    };

    private static async Task<int> AddCustomerAsync(ApplicationDbContext db, string name)
    {
        db.Customers.Add(new Customer { CustomerName = name, Type = CustomerType.Customer, Status = CustomerStatus.Active });
        await db.SaveChangesAsync();
        return db.Customers.Single(customer => customer.CustomerName == name).Id;
    }

    private static Task<CustomerNoteStatus> StatusAsync(ApplicationDbContext db, string body) =>
        db.CustomerNotes.Where(note => note.Body == body).Select(note => note.Status).SingleAsync();

    private static Task<CustomerNote> LoadAsync(ApplicationDbContext db, string body) =>
        db.CustomerNotes.Include(note => note.SubNotes).SingleAsync(note => note.Body == body);

    private static DateTime Opened(int year, int month, int day) =>
        new(year, month, day, 16, 0, 0, DateTimeKind.Utc);

    private static ApplicationDbContext NewDb()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new ApplicationDbContext(options);
    }
}
