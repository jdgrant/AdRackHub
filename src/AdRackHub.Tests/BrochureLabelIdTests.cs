using AdRackHub.Data;
using AdRackHub.Models;
using AdRackHub.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AdRackHub.Tests;

public class BrochureLabelIdTests
{
    [Fact]
    public async Task AssignIfMissing_SkipsACodeHeldByAProspect()
    {
        await using var db = NewDb();
        db.Customers.AddRange(
            new Customer
            {
                CustomerName = "Bee One",
                Type = CustomerType.Customer,
                Status = CustomerStatus.Active,
                BrochureCode = "B001"
            },
            new Customer
            {
                CustomerName = "Bee Two Deleted",
                Type = CustomerType.Prospect,
                Status = CustomerStatus.Inactive,
                BrochureCode = "B002"
            });
        var created = new Customer
        {
            CustomerName = "Bee New",
            Type = CustomerType.Customer,
            Status = CustomerStatus.Active
        };
        db.Customers.Add(created);
        await db.SaveChangesAsync();

        await new BrochureLabelIdService(db).AssignIfMissingAsync(created.Id);

        Assert.Equal("B003", created.BrochureCode);
        Assert.Equal("B002", await db.Customers
            .Where(c => c.CustomerName == "Bee Two Deleted")
            .Select(c => c.BrochureCode)
            .SingleAsync());
    }

    private static ApplicationDbContext NewDb()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new ApplicationDbContext(options);
    }
}
