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
            new Contact { Role = ContactRole.Primary, SendInvoice = false, Email = "office@example.com" }
        };

        var addresses = BillingContactHelper.ReminderAddresses(contacts);

        Assert.Equal(["nancy@example.com"], addresses.To);
        Assert.Equal(["office@example.com"], addresses.Cc);
        Assert.Equal(BillingContactHelper.InvoiceReminderBcc, addresses.Bcc);
    }
}
