using AdRackHub.Models;
using Xunit;

namespace AdRackHub.Tests;

public class BillingContactHelperTests
{
    [Fact]
    public void ReminderAddressesShowToCcAndBcc()
    {
        var contacts = new[]
        {
            new Contact { Role = ContactRole.Billing, SendInvoice = true, Email = " " },
            new Contact { Role = ContactRole.Billing, SendInvoice = false, Email = "nancy@example.com" },
            new Contact { Role = ContactRole.Primary, SendInvoice = false, Email = "office@example.com" },
            new Contact { Role = ContactRole.Other, SendInvoice = false, Email = "kendall@example.com" }
        };

        var addresses = BillingContactHelper.ReminderAddresses(contacts, "accounts@example.com");

        Assert.Equal(
            ["nancy@example.com", "office@example.com", "kendall@example.com", "accounts@example.com"],
            addresses.To);
        Assert.Empty(addresses.Cc);
        Assert.Equal(BillingContactHelper.InvoiceReminderBcc, addresses.Bcc);
    }

    [Fact]
    public void ReminderAddressesIncludeAContactWhoIsNotMarkedForInvoices()
    {
        var contacts = new[]
        {
            new Contact { Role = ContactRole.Billing, SendInvoice = true, Email = " " },
            new Contact { Role = ContactRole.Other, SendInvoice = false, Email = "kendall@example.com" }
        };

        var addresses = BillingContactHelper.ReminderAddresses(contacts);

        Assert.Equal(["kendall@example.com"], addresses.To);
    }
}
