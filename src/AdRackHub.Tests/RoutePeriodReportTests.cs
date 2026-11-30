using AdRackHub.Data;
using AdRackHub.Models;
using AdRackHub.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AdRackHub.Tests;

public class RoutePeriodReportTests
{
    [Fact]
    public async Task FourWeekReportReturnsReceiptsRequestsContractDatesAndDriverNotes()
    {
        await using var db = NewDb();
        var exit = new Route { RouteName = "Exit - I-75", Price = 10m, Status = RouteStatus.Active };
        var rest = new Route { RouteName = "Rest Area - I-71", Price = 12m, Status = RouteStatus.Active };
        db.Routes.AddRange(exit, rest);
        await db.SaveChangesAsync();

        var exitCustomer = new Customer { CustomerName = "Exit Museum", Type = CustomerType.Customer, Status = CustomerStatus.Active };
        var restCustomer = new Customer { CustomerName = "Rest Museum", Type = CustomerType.Customer, Status = CustomerStatus.Active };
        var unaffiliated = new Customer { CustomerName = "No Route Museum", Type = CustomerType.Customer, Status = CustomerStatus.Active };
        db.Customers.AddRange(exitCustomer, restCustomer, unaffiliated);
        await db.SaveChangesAsync();

        var exitAssignment = new CustomerRoute { CustomerId = exitCustomer.Id, RouteId = exit.Id, Status = CustomerRouteStatus.Active };
        var restAssignment = new CustomerRoute { CustomerId = restCustomer.Id, RouteId = rest.Id, Status = CustomerRouteStatus.Active };
        db.CustomerRoutes.AddRange(exitAssignment, restAssignment);

        var datedContract = new CustomerContract
        {
            CustomerId = exitCustomer.Id,
            ContractName = "Exit 2026",
            ContractStartDate = new DateOnly(2026, 11, 15),
            ContractEndDate = new DateOnly(2027, 11, 14)
        };
        var notedContract = new CustomerContract
        {
            CustomerId = exitCustomer.Id,
            ContractName = "Exit notes",
            DriversNotes = "Use the side door",
            ContractStartDate = new DateOnly(2025, 1, 1),
            ContractEndDate = new DateOnly(2025, 12, 31)
        };
        var restContract = new CustomerContract
        {
            CustomerId = restCustomer.Id,
            ContractName = "Rest notes",
            DriversNotes = "Rest area only",
            ContractStartDate = new DateOnly(2026, 11, 10)
        };
        db.CustomerContracts.AddRange(datedContract, notedContract, restContract);
        await db.SaveChangesAsync();
        db.CustomerContractRoutes.AddRange(
            new CustomerContractRoute { CustomerContractId = datedContract.Id, RouteId = exit.Id, BillingAmount = 10m },
            new CustomerContractRoute { CustomerContractId = notedContract.Id, RouteId = exit.Id, BillingAmount = 10m },
            new CustomerContractRoute { CustomerContractId = restContract.Id, RouteId = rest.Id, BillingAmount = 12m });

        db.CustomerBrochureInventories.AddRange(
            Inventory(exitCustomer.Id, new DateOnly(2026, 11, 1), BrochureInventoryKind.Received, 40),
            Inventory(exitCustomer.Id, new DateOnly(2026, 10, 31), BrochureInventoryKind.Received, 5),
            Inventory(exitCustomer.Id, new DateOnly(2026, 11, 3), BrochureInventoryKind.Count, 80),
            Inventory(restCustomer.Id, new DateOnly(2026, 11, 10), BrochureInventoryKind.Received, 15),
            Inventory(unaffiliated.Id, new DateOnly(2026, 11, 12), BrochureInventoryKind.Received, 7));
        db.CustomerNotes.Add(new CustomerNote
        {
            CustomerId = exitCustomer.Id,
            Kind = CustomerNoteKind.BrochuresNeeded,
            Status = CustomerNoteStatus.Working,
            Body = "Need a refill",
            CreatedAt = new DateTime(2026, 1, 4, 16, 0, 0, DateTimeKind.Utc)
        });
        db.CustomerNotes.Add(new CustomerNote
        {
            CustomerId = restCustomer.Id,
            Kind = CustomerNoteKind.BrochuresNeeded,
            Status = CustomerNoteStatus.New,
            Body = "Rest refill",
            CreatedAt = new DateTime(2026, 11, 2, 16, 0, 0, DateTimeKind.Utc)
        });
        db.ContractHistoryLines.AddRange(
            new ContractHistoryLine
            {
                ContractName = "Old exit contract",
                CustomerId = exitCustomer.Id,
                HubName = exitCustomer.CustomerName,
                RouteId = exit.Id,
                RouteName = exit.RouteName,
                Product = "Exits",
                StartDate = new DateOnly(2024, 1, 1),
                EndDate = new DateOnly(2026, 11, 20)
            },
            new ContractHistoryLine
            {
                ContractName = "Closed last year",
                RouteId = exit.Id,
                RouteName = exit.RouteName,
                Product = "Exits",
                StartDate = new DateOnly(2025, 1, 1),
                EndDate = new DateOnly(2025, 12, 31)
            });
        await db.SaveChangesAsync();

        var report = await new RoutePeriodReportService(db, new BrochureReceiptActivityService(db))
            .BuildAsync("2026-11-28", 4, "Exits", null, "https://hub.ad-rack.net", CancellationToken.None);

        Assert.Equal(200, report.StatusCode);
        var body = report.Body!;
        Assert.True(body.ReadOnly);
        Assert.Equal("2026-11-01", body.From);
        Assert.Equal("2026-11-28", body.To);
        Assert.Equal(4, body.Weeks);
        Assert.Equal("Exits", body.Product);
        Assert.Contains(RoutePeriodReportService.ContractAuditGap, body.NotRecorded);
        Assert.Contains(RoutePeriodReportService.DriverNoteGap, body.NotRecorded);
        Assert.Contains(RoutePeriodReportService.StopChangeGap, body.NotRecorded);
        Assert.True(body.IncludeStopChanges);
        Assert.False(body.StopChangesAvailable);
        Assert.Empty(body.StopChanges);
        Assert.Contains("does not record the date a stop", body.StopChangesNote);

        var receipt = Assert.Single(body.Receipts);
        Assert.Equal(exitCustomer.Id, receipt.CustomerId);
        Assert.Equal("2026-11-01", receipt.InventoryDate);
        Assert.Equal(40, receipt.Quantity);
        Assert.Contains("tab=brochures", receipt.HubUrl);
        var assignment = Assert.Single(receipt.RouteAssignments);
        Assert.Equal(exit.Id, assignment.RouteId);
        Assert.Equal("Exits", assignment.Product);
        Assert.Contains($"/CustomerRoutes/Edit/{exitAssignment.Id}", assignment.HubUrl);
        Assert.Contains($"/Routes/Details/{exit.Id}", assignment.RouteHubUrl);

        var request = Assert.Single(body.OpenBrochureRequests);
        Assert.Equal("Need a refill", request.Body);
        Assert.Equal("Working", request.Status);
        Assert.Contains("tab=activity", request.HubUrl);

        var contract = Assert.Single(body.ContractDates);
        Assert.Equal("Exit 2026", contract.ContractName);
        Assert.Contains("start", contract.DatesInWindow);
        Assert.DoesNotContain("end", contract.DatesInWindow);
        Assert.Contains($"/CustomerContracts/Edit/{datedContract.Id}", contract.HubUrl);
        Assert.Contains(contract.ContractRoutes, link => link.RouteId == exit.Id && link.RouteHubUrl.Contains($"/Routes/Details/{exit.Id}"));

        var history = Assert.Single(body.ContractHistory);
        Assert.Equal("Old exit contract", history.ContractName);
        Assert.Equal("2026-11-20", history.EndDate);
        Assert.Contains($"/Customers/Details/{exitCustomer.Id}", history.CustomerHubUrl);
        Assert.Contains($"/Routes/Details/{exit.Id}", history.RouteHubUrl);

        var note = Assert.Single(body.DriverNotes);
        Assert.Equal("Use the side door", note.DriversNotes);
        Assert.Null(note.RecordedAt);
        Assert.Contains($"/CustomerContracts/Edit/{notedContract.Id}", note.HubUrl);
        Assert.Contains(note.RouteAssignments, row => row.RouteId == exit.Id);
    }

    [Fact]
    public async Task RestAreaReportOmitsStopChangesAndExitRows()
    {
        await using var db = NewDb();
        var exit = new Route { RouteName = "Exit - I-75", Price = 10m, Status = RouteStatus.Active };
        var rest = new Route { RouteName = "Rest Area - I-71", Price = 12m, Status = RouteStatus.Active };
        db.Routes.AddRange(exit, rest);
        await db.SaveChangesAsync();
        var exitCustomer = new Customer { CustomerName = "Exit Museum", Type = CustomerType.Customer, Status = CustomerStatus.Active };
        var restCustomer = new Customer { CustomerName = "Rest Museum", Type = CustomerType.Customer, Status = CustomerStatus.Active };
        db.Customers.AddRange(exitCustomer, restCustomer);
        await db.SaveChangesAsync();
        db.CustomerRoutes.AddRange(
            new CustomerRoute { CustomerId = exitCustomer.Id, RouteId = exit.Id },
            new CustomerRoute { CustomerId = restCustomer.Id, RouteId = rest.Id });
        db.CustomerBrochureInventories.AddRange(
            Inventory(exitCustomer.Id, new DateOnly(2026, 11, 4), BrochureInventoryKind.Received, 9),
            Inventory(restCustomer.Id, new DateOnly(2026, 11, 4), BrochureInventoryKind.Received, 4));
        db.CustomerNotes.Add(new CustomerNote
        {
            CustomerId = restCustomer.Id,
            Kind = CustomerNoteKind.BrochuresNeeded,
            Status = CustomerNoteStatus.New,
            Body = "Rest refill",
            CreatedAt = new DateTime(2026, 11, 1, 16, 0, 0, DateTimeKind.Utc)
        });
        await db.SaveChangesAsync();

        var service = new RoutePeriodReportService(db, new BrochureReceiptActivityService(db));
        var restReport = await service.BuildAsync("2026-11-28", 4, "RestArea", rest.Id, "https://hub.ad-rack.net", CancellationToken.None);
        Assert.Equal(200, restReport.StatusCode);
        Assert.False(restReport.Body!.IncludeStopChanges);
        Assert.Empty(restReport.Body.StopChanges);
        Assert.Contains("Rest Area", restReport.Body.StopChangesNote);
        Assert.Equal(restCustomer.CustomerName, Assert.Single(restReport.Body.Receipts).CustomerName);
        Assert.Equal("Rest refill", Assert.Single(restReport.Body.OpenBrochureRequests).Body);

        var mismatched = await service.BuildAsync("2026-11-28", 4, "Exits", rest.Id, "https://hub.ad-rack.net", CancellationToken.None);
        Assert.Equal(400, mismatched.StatusCode);

        var all = await service.BuildAsync("2026-11-28", 4, "all", null, "https://hub.ad-rack.net", CancellationToken.None);
        Assert.Equal(2, all.Body!.Receipts.Count);
        Assert.True(all.Body.IncludeStopChanges);
        Assert.False(all.Body.StopChangesAvailable);
    }

    private static CustomerBrochureInventory Inventory(int customerId, DateOnly date, BrochureInventoryKind kind, int quantity) =>
        new()
        {
            CustomerId = customerId,
            InventoryDate = date,
            Kind = kind,
            Quantity = quantity,
            CreatedAt = new DateTime(date.Year, date.Month, date.Day, 16, 0, 0, DateTimeKind.Utc)
        };

    private static ApplicationDbContext NewDb()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new ApplicationDbContext(options);
    }
}
