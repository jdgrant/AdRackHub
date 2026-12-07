using AdRackHub.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using Xunit;

namespace AdRackHub.Tests;

public class InvoiceReminderPdfTests
{
    [Fact]
    public void ActivityBodyRecordsTheReminder()
    {
        var sentAt = new DateTime(2026, 12, 7, 2, 15, 0, DateTimeKind.Utc);
        var body = InvoiceReminderLog.ActivityBody(
            "Reminder: Invoice #53 from Ad-Rack Services",
            sentAt,
            "Nancy Hamann nancy@example.com",
            [],
            "jon@ad-rack.net",
            "AdRack-53.pdf");

        Assert.Contains("Reminder: Invoice #53 from Ad-Rack Services", body);
        Assert.Contains("Sent to Nancy Hamann nancy@example.com | Dec 6, 2026, 9:15 PM ET", body);
        Assert.Contains("BCC jon@ad-rack.net", body);
        Assert.Contains("Attached AdRack-53.pdf", body);
        Assert.Equal("nancy@example.com", InvoiceReminderLog.RecipientSummary(["nancy@example.com"]));
    }

    [Fact]
    public void ReminderUsesTheInvoiceFileNotALaterContractPdf()
    {
        var root = Path.Combine(Path.GetTempPath(), "adrack-reminder-pdf-" + Guid.NewGuid().ToString("N"));
        var invoices = Path.Combine(root, "App_Data", "Uploads", "invoices");
        Directory.CreateDirectory(invoices);
        try
        {
            File.WriteAllBytes(Path.Combine(invoices, "AdRack-103-58.pdf"), [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(invoices, "AdRack-103-53.pdf"), [4, 5, 6, 7]);
            File.WriteAllBytes(Path.Combine(invoices, "AdRack-53.pdf"), [8]);

            var pdfs = new InvoicePdfStorageService(new TestHost(root));
            var path = pdfs.ResolveReminderFile("53", [new ReminderPdfSource(103, "AdRack-103-58.pdf", "58")]);

            Assert.Equal(Path.Combine(invoices, "AdRack-103-53.pdf"), path);
            Assert.False(InvoicePdfStorageService.FileMatchesInvoiceNumber("AdRack-103-58.pdf", "53"));
            Assert.False(InvoicePdfStorageService.FileMatchesInvoiceNumber("AdRack-153.pdf", "53"));
            Assert.True(InvoicePdfStorageService.FileMatchesInvoiceNumber("AdRack-53.pdf", "53"));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private sealed class TestHost(string contentRoot) : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "AdRackHub.Tests";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = contentRoot;
        public string EnvironmentName { get; set; } = "Development";
        public string ContentRootPath { get; set; } = contentRoot;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
