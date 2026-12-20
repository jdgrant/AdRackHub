using AdRackHub.Data;
using AdRackHub.Models;
using AdRackHub.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AdRackHub.Tests;

public class DueBillingSuccessionTests
{
    [Fact]
    public async Task DueListOmitsAnOpenEndedContractCoveredByALaterRenewal()
    {
        await using var db = NewDb();
        db.Customers.Add(new Customer
        {
            CustomerName = "Lebanon Tourism",
            Type = CustomerType.Customer,
            Status = CustomerStatus.Active
        });
        db.Routes.Add(new Route { RouteName = "I-65 & 24", Price = 300 });
        await db.SaveChangesAsync();

        var customer = db.Customers.Single();
        var route = db.Routes.Single();
        db.CustomerContracts.AddRange(
            new CustomerContract
            {
                CustomerId = customer.Id,
                ContractName = "Lebanon Tourism 2026",
                Term = BillingFrequency.Quarterly,
                BillingMonthCount = 3,
                ServiceMonthMask = SubscribedMonths.AllMonthsMask,
                ContractStartDate = new DateOnly(2027, 1, 1),
                NextBillDate = new DateOnly(2027, 1, 1),
                ContractRoutes = [new CustomerContractRoute { RouteId = route.Id, BillingAmount = 600m }]
            },
            new CustomerContract
            {
                CustomerId = customer.Id,
                ContractName = "Lebanon Tourism 2027",
                Term = BillingFrequency.Quarterly,
                BillingMonthCount = 3,
                ServiceMonthMask = SubscribedMonths.AllMonthsMask,
                ContractStartDate = new DateOnly(2027, 1, 1),
                ContractEndDate = new DateOnly(2027, 12, 31),
                NextBillDate = new DateOnly(2027, 1, 1),
                ContractRoutes = [new CustomerContractRoute { RouteId = route.Id, BillingAmount = 600m }]
            });
        await db.SaveChangesAsync();

        var billing = new MonthlyBillingService(db, null!, null!, NullLogger<MonthlyBillingService>.Instance);
        var due = await billing.GetDueBillingsAsync(2027, 1);

        var item = Assert.Single(due);
        Assert.Equal("Lebanon Tourism 2027", item.ContractName);
        Assert.Equal(600m, item.Amount);
    }

    [Fact]
    public async Task DueListKeepsAStoredZeroAmount()
    {
        await using var db = NewDb();
        db.Customers.Add(new Customer
        {
            CustomerName = "Ad-rack",
            Type = CustomerType.Customer,
            Status = CustomerStatus.Active
        });
        db.Routes.Add(new Route { RouteName = "I-65 South", Price = 300 });
        await db.SaveChangesAsync();

        var customer = db.Customers.Single();
        var route = db.Routes.Single();
        db.CustomerContracts.Add(new CustomerContract
        {
            CustomerId = customer.Id,
            ContractName = "Ad-rack Contract",
            Term = BillingFrequency.Quarterly,
            BillingMonthCount = 3,
            ServiceMonthMask = SubscribedMonths.AllMonthsMask,
            NextBillDate = new DateOnly(2027, 1, 1),
            ContractRoutes = [new CustomerContractRoute { RouteId = route.Id, BillingAmount = 0m }]
        });
        await db.SaveChangesAsync();

        var billing = new MonthlyBillingService(db, null!, null!, NullLogger<MonthlyBillingService>.Instance);
        var due = await billing.GetDueBillingsAsync(2027, 1);

        var item = Assert.Single(due);
        Assert.Equal(0m, item.Amount);
    }

    static ApplicationDbContext NewDb()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new ApplicationDbContext(options);
    }
}
