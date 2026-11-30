using AdRackHub.Data;
using AdRackHub.Models;
using AdRackHub.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AdRackHub.Tests;

public class DriverChangeReportTests
{
    [Fact]
    public async Task ExitReportShowsStopNoteAndReceiptAndRestAreaOmitsStops()
    {
        await using var db = NewDb();
        var exit = new Route { RouteName = "Exit - I-75", Price = 10m, Status = RouteStatus.Active };
        var rest = new Route { RouteName = "Rest Area - I-71", Price = 12m, Status = RouteStatus.Active };
        db.Routes.AddRange(exit, rest);
        var exitCustomer = new Customer { CustomerName = "Exit Museum", Type = CustomerType.Customer, Status = CustomerStatus.Active };
        var restCustomer = new Customer { CustomerName = "Rest Museum", Type = CustomerType.Customer, Status = CustomerStatus.Active };
        db.Customers.AddRange(exitCustomer, restCustomer);
        await db.SaveChangesAsync();

        var exitAssignment = new CustomerRoute { CustomerId = exitCustomer.Id, RouteId = exit.Id, Status = CustomerRouteStatus.Active };
        var restAssignment = new CustomerRoute { CustomerId = restCustomer.Id, RouteId = rest.Id, Status = CustomerRouteStatus.Active };
        var exitStop = new Stop { RouteId = exit.Id, StopName = "Exit 5", StopType = StopType.Hotel };
        var restStop = new Stop { RouteId = rest.Id, StopName = "Northbound", StopType = StopType.RestArea };
        db.AddRange(exitAssignment, restAssignment, exitStop, restStop);
        await db.SaveChangesAsync();
        db.CustomerRouteStops.AddRange(
            new CustomerRouteStop { CustomerRouteId = exitAssignment.Id, StopId = exitStop.Id },
            new CustomerRouteStop { CustomerRouteId = restAssignment.Id, StopId = restStop.Id });

        var contract = new CustomerContract
        {
            CustomerId = exitCustomer.Id,
            ContractName = "Exit 2026",
            ContractStartDate = new DateOnly(2026, 1, 1)
        };
        db.CustomerContracts.Add(contract);
        await db.SaveChangesAsync();
        db.CustomerContractRoutes.Add(new CustomerContractRoute
        {
            CustomerContractId = contract.Id,
            RouteId = exit.Id,
            BillingAmount = 10m
        });
        contract.DriversNotes = "Use the side door";
        db.CustomerBrochureInventories.Add(new CustomerBrochureInventory
        {
            CustomerId = exitCustomer.Id,
            InventoryDate = DateOnly.FromDateTime(DateTime.Today),
            Kind = BrochureInventoryKind.Received,
            Quantity = 40
        });
        await db.SaveChangesAsync();

        var service = new DriverChangeReportService(db);
        var ending = DateOnly.FromDateTime(DateTime.Today).ToString("yyyy-MM-dd");
        var exits = await service.BuildAsync(ending, 4, "Exits", null, CancellationToken.None);
        var exitSection = Assert.Single(exits.Routes, section => section.RouteId == exit.Id);
        Assert.Contains(exitSection.Lines, line => line.Text.Contains("added at Exit 5"));
        Assert.Contains(exitSection.Lines, line => line.Text.Contains("Use the side door"));
        Assert.Contains(exitSection.Lines, line => line.Text.Contains("received 40 brochures"));
        Assert.DoesNotContain(exits.Routes, section => section.RouteId == rest.Id);

        var restReport = await service.BuildAsync(ending, 4, "RestArea", null, CancellationToken.None);
        Assert.False(restReport.IncludesStopChanges);
        var restLines = restReport.Routes.SelectMany(section => section.Lines).Select(line => line.Text);
        Assert.DoesNotContain(restLines, text => text.Contains("added at"));

        var pdf = await service.BuildPdfAsync(ending, 4, "Exits", exit.Id, CancellationToken.None);
        Assert.True(pdf.Length > 100);
        Assert.Equal((byte)'%', pdf[0]);
    }

    private static ApplicationDbContext NewDb()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new ApplicationDbContext(options);
    }
}
