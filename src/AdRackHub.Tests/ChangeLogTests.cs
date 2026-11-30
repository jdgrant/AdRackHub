using AdRackHub.Data;
using AdRackHub.Models;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AdRackHub.Tests;

public class ChangeLogTests
{
    [Fact]
    public async Task StopAssignmentInsertIsLoggedWithRouteCustomerAndStop()
    {
        await using var db = NewDb();
        var route = new Route { RouteName = "Exit - I-64", Price = 10m, Status = RouteStatus.Active };
        var customer = new Customer { CustomerName = "Cave Museum", Type = CustomerType.Customer, Status = CustomerStatus.Active };
        db.AddRange(route, customer);
        await db.SaveChangesAsync();
        var stop = new Stop { RouteId = route.Id, StopName = "Exit 2", StopType = StopType.Hotel };
        var assignment = new CustomerRoute { CustomerId = customer.Id, RouteId = route.Id, Status = CustomerRouteStatus.Active };
        db.AddRange(stop, assignment);
        await db.SaveChangesAsync();

        db.CustomerRouteStops.Add(new CustomerRouteStop { CustomerRouteId = assignment.Id, StopId = stop.Id });
        await db.SaveChangesAsync();

        var log = Assert.Single(await db.ChangeLogs.Where(row => row.ChangeType == ChangeTypes.StopAssignment).ToListAsync());
        Assert.Equal(ChangeActions.Insert, log.Action);
        Assert.Equal(route.Id, log.RouteId);
        Assert.Equal(customer.Id, log.CustomerId);
        Assert.Equal(stop.Id, log.StopId);
        Assert.Equal(assignment.Id, log.CustomerRouteId);
        Assert.DoesNotContain(await db.ChangeLogs.ToListAsync(), row => row.EntityName == nameof(ChangeLog));
    }

    [Fact]
    public async Task DriversNoteUpdateRecordsOldAndNewTextWithoutAContractRow()
    {
        await using var db = NewDb();
        var customer = new Customer { CustomerName = "Cave Museum", Type = CustomerType.Customer, Status = CustomerStatus.Active };
        db.Customers.Add(customer);
        await db.SaveChangesAsync();
        var contract = new CustomerContract
        {
            CustomerId = customer.Id,
            ContractName = "2026",
            ContractStartDate = new DateOnly(2026, 1, 1),
            DriversNotes = "Side door"
        };
        db.CustomerContracts.Add(contract);
        await db.SaveChangesAsync();

        contract.DriversNotes = "Use the back lot";
        db.Update(contract);
        await db.SaveChangesAsync();

        var note = Assert.Single(
            await db.ChangeLogs.Where(row => row.ChangeType == ChangeTypes.DriverNote).ToListAsync(),
            row => row.Action == ChangeActions.Update);
        Assert.Contains("FROM: Side door", note.Detail);
        Assert.Contains("TO: Use the back lot", note.Detail);
        Assert.Equal(contract.Id, note.ContractId);
        Assert.DoesNotContain(
            await db.ChangeLogs.Where(row => row.Action == ChangeActions.Update).ToListAsync(),
            row => row.ChangeType == ChangeTypes.Contract);
    }

    [Fact]
    public async Task ReplacingTheSameContractRouteDoesNotLog()
    {
        await using var db = NewDb();
        var route = new Route { RouteName = "Exit - I-64", Price = 10m, Status = RouteStatus.Active };
        var customer = new Customer { CustomerName = "Cave Museum", Type = CustomerType.Customer, Status = CustomerStatus.Active };
        db.AddRange(route, customer);
        await db.SaveChangesAsync();
        var contract = new CustomerContract { CustomerId = customer.Id, ContractName = "2026" };
        db.CustomerContracts.Add(contract);
        await db.SaveChangesAsync();
        db.CustomerContractRoutes.Add(new CustomerContractRoute
        {
            CustomerContractId = contract.Id,
            RouteId = route.Id,
            BillingAmount = 10m
        });
        await db.SaveChangesAsync();

        var before = await db.ChangeLogs.CountAsync();
        var existing = await db.CustomerContractRoutes.ToListAsync();
        db.CustomerContractRoutes.RemoveRange(existing);
        db.CustomerContractRoutes.Add(new CustomerContractRoute
        {
            CustomerContractId = contract.Id,
            RouteId = route.Id,
            BillingAmount = 10m
        });
        await db.SaveChangesAsync();

        Assert.Equal(before, await db.ChangeLogs.CountAsync());
        Assert.Equal(1, await db.CustomerContractRoutes.CountAsync());
    }

    [Fact]
    public async Task SavingTheSameDriversNoteDoesNotLogAgain()
    {
        await using var db = NewDb();
        var customer = new Customer { CustomerName = "Cave Museum", Type = CustomerType.Customer, Status = CustomerStatus.Active };
        db.Customers.Add(customer);
        await db.SaveChangesAsync();
        var contract = new CustomerContract
        {
            CustomerId = customer.Id,
            ContractName = "2026",
            DriversNotes = "Side door"
        };
        db.CustomerContracts.Add(contract);
        await db.SaveChangesAsync();
        var before = await db.ChangeLogs.CountAsync(row => row.ChangeType == ChangeTypes.DriverNote);

        contract.DriversNotes = "Side door";
        db.Update(contract);
        await db.SaveChangesAsync();

        Assert.Equal(before, await db.ChangeLogs.CountAsync(row => row.ChangeType == ChangeTypes.DriverNote));
    }

    private static ApplicationDbContext NewDb()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new ApplicationDbContext(options);
    }
}
