using AdRackHub.Data;
using AdRackHub.Models;
using AdRackHub.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AdRackHub.Tests;

public class DriverNotesIssueTests
{
    [Fact]
    public async Task PublishKeepsCheckedLinesAndTheNextDraftStartsAfterThem()
    {
        await using var db = NewDb();
        var route = new Route { RouteName = "Exit - I-75", Price = 10m, Status = RouteStatus.Active };
        var customer = new Customer { CustomerName = "Exit Museum", Type = CustomerType.Customer, Status = CustomerStatus.Active };
        db.AddRange(route, customer);
        await db.SaveChangesAsync();
        var assignment = new CustomerRoute { CustomerId = customer.Id, RouteId = route.Id, Status = CustomerRouteStatus.Active };
        var stop = new Stop { RouteId = route.Id, StopName = "Exit 5", StopType = StopType.Hotel };
        db.AddRange(assignment, stop);
        await db.SaveChangesAsync();
        db.CustomerRouteStops.Add(new CustomerRouteStop { CustomerRouteId = assignment.Id, StopId = stop.Id });
        db.CustomerBrochureInventories.Add(new CustomerBrochureInventory
        {
            CustomerId = customer.Id,
            InventoryDate = DateOnly.FromDateTime(DateTime.Today),
            Kind = BrochureInventoryKind.Received,
            Quantity = 40
        });
        db.CustomerNotes.Add(new CustomerNote
        {
            CustomerId = customer.Id,
            Kind = CustomerNoteKind.BrochuresNeeded,
            Status = CustomerNoteStatus.New,
            Body = "Need a refill"
        });
        await db.SaveChangesAsync();

        var changes = new DriverChangeReportService(db);
        var notes = new DriverNotesIssueService(db, changes);
        var draft = await notes.DraftAsync(CancellationToken.None);
        Assert.Contains(draft.Items, item => item.Text.Contains("added at Exit 5"));
        Assert.Contains(draft.Items, item => item.Text.Contains("received 40 brochures"));
        Assert.Contains(draft.Items, item => item.Text.Contains("needs brochures"));

        var stopItem = draft.Items.Single(item => item.Text.Contains("added at Exit 5"));
        var shown = draft.Items.Select(item => item.Key).ToArray();
        var included = draft.Items.Where(item => item.Key != stopItem.Key).Select(item => item.Key).ToArray();
        var id = await notes.PublishAsync(shown, included, "Ada", CancellationToken.None);
        var document = await notes.GetAsync(id, CancellationToken.None);
        Assert.NotNull(document);
        var lines = document!.Sections.SelectMany(section => section.Lines).Select(line => line.Text).ToList();
        Assert.DoesNotContain(lines, text => text.Contains("added at Exit 5"));
        Assert.Contains(lines, text => text.Contains("received 40 brochures"));
        Assert.Contains(lines, text => text.Contains("needs brochures"));

        var next = await notes.DraftAsync(CancellationToken.None);
        Assert.Empty(next.Items);
        Assert.Equal(id, next.PreviousIssueId);

        var pdf = await notes.PdfAsync(id, CancellationToken.None);
        Assert.NotNull(pdf);
        Assert.True(pdf!.Length > 100);
    }

    [Fact]
    public async Task StopAddedOnTheWrongRouteShowsOnItsCurrentRouteWithCity()
    {
        await using var db = NewDb();
        var ohio = new Route { RouteName = "Exit - Central OH", Price = 10m, Status = RouteStatus.Active };
        var kentucky = new Route { RouteName = "Exit - I-65 & 24", Price = 10m, Status = RouteStatus.Active };
        db.Routes.AddRange(ohio, kentucky);
        await db.SaveChangesAsync();
        var stop = new Stop
        {
            RouteId = ohio.Id,
            StopName = "Everhome Suites",
            City = "Bowling Green",
            State = "KY",
            StopType = StopType.Hotel
        };
        db.Stops.Add(stop);
        await db.SaveChangesAsync();
        stop.RouteId = kentucky.Id;
        await db.SaveChangesAsync();

        var notes = new DriverNotesIssueService(db, new DriverChangeReportService(db));
        var draft = await notes.DraftAsync(CancellationToken.None);
        var line = Assert.Single(draft.Items, item => item.Text.Contains("Everhome"));
        Assert.Equal("Exit - I-65 & 24", line.Routes);
        Assert.Contains("Bowling Green, KY", line.Text);
        Assert.DoesNotContain(draft.Items, item => item.Routes.Contains("Central OH"));
    }

    [Fact]
    public async Task AReceiptOnTwoRoutesIsListedUnderEachRoute()
    {
        await using var db = NewDb();
        var first = new Route { RouteName = "Exit - I-65 & 24", Price = 10m, Status = RouteStatus.Active };
        var second = new Route { RouteName = "Exit - Louisville", Price = 10m, Status = RouteStatus.Active };
        var customer = new Customer { CustomerName = "KY Trails", Type = CustomerType.Customer, Status = CustomerStatus.Active };
        db.AddRange(first, second, customer);
        await db.SaveChangesAsync();
        db.CustomerRoutes.AddRange(
            new CustomerRoute { CustomerId = customer.Id, RouteId = first.Id, Status = CustomerRouteStatus.Active },
            new CustomerRoute { CustomerId = customer.Id, RouteId = second.Id, Status = CustomerRouteStatus.Active });
        db.CustomerBrochureInventories.Add(new CustomerBrochureInventory
        {
            CustomerId = customer.Id,
            InventoryDate = DateOnly.FromDateTime(DateTime.Today),
            Kind = BrochureInventoryKind.Received,
            Quantity = 600
        });
        await db.SaveChangesAsync();

        var notes = new DriverNotesIssueService(db, new DriverChangeReportService(db));
        var draft = await notes.DraftAsync(CancellationToken.None);
        var lines = draft.Items.Where(item => item.Text.Contains("received 600 brochures")).ToList();
        Assert.Equal(2, lines.Count);
        Assert.Contains(lines, item => item.Routes == "Exit - I-65 & 24");
        Assert.Contains(lines, item => item.Routes == "Exit - Louisville");
    }

    private static ApplicationDbContext NewDb()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new ApplicationDbContext(options);
    }
}
