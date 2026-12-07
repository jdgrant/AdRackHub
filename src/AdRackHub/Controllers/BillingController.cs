using AdRackHub.Data;
using AdRackHub.Models;
using AdRackHub.Services;
using AdRackHub.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AdRackHub.Controllers;

[Authorize(Policy = AppRoles.Customers)]
public class BillingController : Controller
{
    private readonly ApplicationDbContext _context;
    private readonly MonthlyBillingService _billingService;
    private readonly WaveSessionService _waveSession;
    private readonly InvoicePdfStorageService _invoicePdfs;
    private readonly WaveApiService _waveApi;
    private readonly WavePocTokenStore _wavePocTokens;
    private readonly WaveOptions _waveOptions;
    private readonly MailgunOptions _mailgunOptions;
    private readonly InvoiceReminderTemplateService _reminderTemplates;
    private readonly MailgunInvoiceEmailService _mailgun;

    public BillingController(
        ApplicationDbContext context,
        MonthlyBillingService billingService,
        WaveSessionService waveSession,
        InvoicePdfStorageService invoicePdfs,
        WaveApiService waveApi,
        WavePocTokenStore wavePocTokens,
        IOptions<WaveOptions> waveOptions,
        IOptions<MailgunOptions> mailgunOptions,
        InvoiceReminderTemplateService reminderTemplates,
        MailgunInvoiceEmailService mailgun)
    {
        _context = context;
        _billingService = billingService;
        _waveSession = waveSession;
        _invoicePdfs = invoicePdfs;
        _waveApi = waveApi;
        _wavePocTokens = wavePocTokens;
        _waveOptions = waveOptions.Value;
        _mailgunOptions = mailgunOptions.Value;
        _reminderTemplates = reminderTemplates;
        _mailgun = mailgun;
    }

    public async Task<IActionResult> Index(int? year, int? month)
    {
        var now = DateTime.Today;
        var selectedYear = year ?? now.Year;
        var selectedMonth = month ?? now.Month;

        var model = new BillingPageViewModel
        {
            Year = selectedYear,
            Month = selectedMonth,
            PeriodLabel = BillingDueCalculator.PeriodLabel(selectedYear, selectedMonth),
            DueContracts = await _billingService.GetDueContractsAsync(selectedYear, selectedMonth),
            Run = await _billingService.GetRunAsync(selectedYear, selectedMonth),
            SubmittedInvoices = await _billingService.GetSubmittedInvoicesAsync(selectedYear, selectedMonth),
            WaveConfigured = _waveSession.IsReady,
            CreateOnSendConfigured = _waveSession.IsReady,
            WaveSessionExpired = _waveSession.NeedsBusinessReset,
            WaveOAuthConfigured = _waveSession.IsOAuthConfigured,
            WaveConnected = _waveSession.IsReady && !_waveSession.NeedsBusinessReset,
            WaveBusinessName = _waveSession.ConnectedBusinessName,
            WaveClientId = WaveAppCredentials().ClientId,
            MailgunConfigured = _mailgunOptions.IsConfigured,
            BatchPdfContractIds = ParseIdList(TempData["BatchPdfContractIds"] as string)
        };

        model.MissingBillingContacts = await GetMissingBillingContactsAsync(model.DueContractSummaries);
        await ApplyInvoicePdfAvailabilityAsync(model);

        return View(model);
    }

    public async Task<IActionResult> Forecast(int? year, int? month, bool useProposals = false)
    {
        var now = DateTime.Today;
        var selectedYear = year ?? now.Year;
        var selectedMonth = month ?? now.Month;
        var start = new DateOnly(now.Year, now.Month, 1);
        var (actual, ignored) = await _billingService.GetForecastComparisonAsync(start, 12, selectedYear, selectedMonth, useProposals);
        var selected = actual.FirstOrDefault(m => m.IsSelectedPeriod) ?? actual.FirstOrDefault(m => m.IsCurrentMonth);

        var model = new BillingForecastPageViewModel
        {
            Year = selected?.Year ?? selectedYear,
            Month = selected?.Month ?? selectedMonth,
            UseProposals = useProposals,
            Months = actual,
            IgnoringEndDates = ignored,
            Selected = selected
        };

        return View(model);
    }

    public async Task<IActionResult> Outstanding(string? search, int? weeks, string? age)
    {
        var asOf = DateOnly.FromDateTime(DateTime.Today);
        var minWeeks = weeks is > 0 ? weeks : null;
        var selectedAge = age is OutstandingInvoicesPageViewModel.AgeUnder30
            or OutstandingInvoicesPageViewModel.Age30To60
            or OutstandingInvoicesPageViewModel.AgeOver60
            ? age
            : null;
        var invoices = await _billingService.GetUnreceivedInvoicesAsync();
        var pdfIds = await OutstandingInvoicePdfIdsAsync(invoices);

        var rows = invoices
            .Select(invoice =>
            {
                var invoiceDate = new DateOnly(invoice.BillingRun.Year, invoice.BillingRun.Month, 1);
                var daysLate = Math.Max(0, asOf.DayNumber - invoiceDate.DayNumber);
                return new OutstandingInvoiceRow
                {
                    InvoiceId = invoice.Id,
                    CustomerId = invoice.CustomerId,
                    CustomerName = invoice.Customer.CustomerName,
                    InvoiceReceiptMethod = invoice.Customer.InvoiceReceiptMethod,
                    WaveInvoiceNumber = invoice.WaveInvoiceNumber,
                    Year = invoice.BillingRun.Year,
                    Month = invoice.BillingRun.Month,
                    PeriodLabel = BillingDueCalculator.PeriodLabel(invoice.BillingRun.Year, invoice.BillingRun.Month),
                    InvoiceDate = invoiceDate,
                    DaysLate = daysLate,
                    WeeksLate = daysLate / 7,
                    Amount = invoice.TotalAmount,
                    ContractNames = string.Join(", ", invoice.Lines.Select(l => l.ContractName).Distinct().OrderBy(n => n)),
                    Status = invoice.Status,
                    HasPdf = pdfIds.Contains(invoice.Id),
                    ReminderSentAt = invoice.ReminderSentAt,
                    ReminderSentTo = invoice.ReminderSentTo
                };
            })
            .OrderByDescending(r => r.DaysLate)
            .ThenBy(r => r.CustomerName)
            .ThenByDescending(r => r.InvoiceId)
            .ToList();

        var model = new OutstandingInvoicesPageViewModel
        {
            Search = search?.Trim(),
            MinWeeksLate = minWeeks,
            Age = selectedAge,
            AsOf = asOf,
            WaveConnected = _waveSession.IsReady && !_waveSession.NeedsBusinessReset,
            WaveSessionExpired = _waveSession.NeedsBusinessReset,
            ReminderSubject = (await _reminderTemplates.GetCurrentAsync()).Subject
        };

        if (!string.IsNullOrWhiteSpace(model.Search))
        {
            var term = model.Search;
            rows = rows.Where(r =>
                r.CustomerName.Contains(term, StringComparison.OrdinalIgnoreCase)
                || r.ContractNames.Contains(term, StringComparison.OrdinalIgnoreCase)
                || r.PeriodLabel.Contains(term, StringComparison.OrdinalIgnoreCase)
                || (r.WaveInvoiceNumber?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)
                || r.InvoiceId.ToString().Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        model.AllInvoiceCount = rows.Count;
        model.AllUniqueClientCount = rows.Select(r => r.CustomerId).Distinct().Count();
        model.AllOutstandingAmount = rows.Sum(r => r.Amount);
        model.Under30 = OutstandingInvoicesPageViewModel.Bucket(rows, d => d < 30);
        model.From30To60 = OutstandingInvoicesPageViewModel.Bucket(rows, d => d is >= 30 and <= 60);
        model.Over60 = OutstandingInvoicesPageViewModel.Bucket(rows, d => d > 60);

        if (minWeeks.HasValue)
            rows = rows.Where(r => r.WeeksLate >= minWeeks.Value).ToList();

        rows = selectedAge switch
        {
            OutstandingInvoicesPageViewModel.AgeUnder30 => rows.Where(r => r.DaysLate < 30).ToList(),
            OutstandingInvoicesPageViewModel.Age30To60 => rows.Where(r => r.DaysLate is >= 30 and <= 60).ToList(),
            OutstandingInvoicesPageViewModel.AgeOver60 => rows.Where(r => r.DaysLate > 60).ToList(),
            _ => rows
        };

        model.Invoices = rows;
        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequestFormLimits(ValueCountLimit = 4096)]
    public async Task<IActionResult> PrintOutstandingPdfs(List<int>? invoiceIds, string? search, int? weeks, string? age)
    {
        var ids = (invoiceIds ?? new List<int>()).Where(id => id > 0).Distinct().ToList();
        if (ids.Count == 0)
        {
            TempData["Error"] = "Select at least one invoice.";
            return RedirectToAction(nameof(Outstanding), new { search, weeks, age });
        }

        var selected = await SelectedOutstandingAsync(ids);
        if (selected.Count == 0)
        {
            TempData["Error"] = "Those invoices are no longer outstanding.";
            return RedirectToAction(nameof(Outstanding), new { search, weeks, age });
        }

        var files = await CollectOutstandingInvoicePdfsAsync(selected);
        if (files.Count == 0)
        {
            TempData["Error"] = "None of the selected invoices have a saved PDF yet.";
            return RedirectToAction(nameof(Outstanding), new { search, weeks, age });
        }

        byte[] bytes;
        try
        {
            bytes = _invoicePdfs.Merge(files.Select(file => file.Path).ToList());
        }
        catch (Exception ex)
        {
            TempData["Error"] = $"Could not combine invoice PDFs: {ex.Message}";
            return RedirectToAction(nameof(Outstanding), new { search, weeks, age });
        }

        return File(bytes, "application/pdf", PastDuePdfFileName(age));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequestFormLimits(ValueCountLimit = 4096)]
    public async Task<IActionResult> EmailOutstandingReminders(
        List<int>? invoiceIds,
        string? search,
        int? weeks,
        string? age,
        CancellationToken cancellationToken)
    {
        var ids = (invoiceIds ?? new List<int>()).Where(id => id > 0).Distinct().ToList();
        if (ids.Count == 0)
        {
            TempData["Error"] = "Select at least one invoice.";
            return RedirectToAction(nameof(Outstanding), new { search, weeks, age });
        }

        if (!_mailgunOptions.IsConfigured)
        {
            TempData["Error"] = "Mailgun is not configured.";
            return RedirectToAction(nameof(Outstanding), new { search, weeks, age });
        }

        var selected = await SelectedOutstandingAsync(ids);
        if (selected.Count == 0)
        {
            TempData["Error"] = "Those invoices are no longer outstanding.";
            return RedirectToAction(nameof(Outstanding), new { search, weeks, age });
        }

        var template = await _reminderTemplates.GetCurrentAsync(cancellationToken);
        var customerIds = selected.Select(invoice => invoice.CustomerId).Distinct().ToList();
        var contacts = await _context.Contacts.AsNoTracking()
            .Where(contact => customerIds.Contains(contact.CustomerId))
            .ToListAsync(cancellationToken);
        var contactsByCustomer = contacts.GroupBy(contact => contact.CustomerId)
            .ToDictionary(group => group.Key, group => group.ToList());

        var sent = 0;
        var skipped = new List<string>();
        var skippedNoPdf = new List<string>();
        var failed = new List<string>();
        foreach (var invoice in selected)
        {
            contactsByCustomer.TryGetValue(invoice.CustomerId, out var customerContacts);
            var addresses = BillingContactHelper.ReminderAddresses(customerContacts ?? [], invoice.Customer.Email);
            var name = invoice.Customer.CustomerName;
            if (addresses.To.Count == 0)
            {
                skipped.Add(name);
                continue;
            }

            var data = InvoiceReminderMerge.FromInvoice(invoice);
            var pdf = await InvoiceReminderPdf.TryReadAsync(_context, _invoicePdfs, invoice.Id, cancellationToken);
            if (pdf.Bytes is not { Length: > 0 })
            {
                skippedNoPdf.Add(name);
                continue;
            }

            var result = await _mailgun.SendReminderAsync(
                addresses.To,
                InvoiceReminderMerge.Apply(template.Subject, data),
                InvoiceReminderMerge.Apply(template.Body, data),
                pdf.Bytes,
                pdf.FileName,
                addresses.Cc,
                [addresses.Bcc],
                cancellationToken);
            if (result.Success)
            {
                await LogReminderSentAsync(
                    invoice,
                    addresses.To,
                    addresses.Cc,
                    addresses.Bcc,
                    pdf.FileName,
                    InvoiceReminderMerge.Apply(template.Subject, data),
                    cancellationToken);
                sent++;
            }
            else
                failed.Add($"{name}: {result.ErrorMessage ?? "The reminder could not be sent."}");
        }

        if (sent > 0)
            TempData["Message"] = $"Sent {sent} reminder{(sent == 1 ? "" : "s")} with the invoice PDF attached. The Admin template was not changed.";
        if (skipped.Count > 0 || skippedNoPdf.Count > 0 || failed.Count > 0)
        {
            var notes = new List<string>();
            if (skipped.Count > 0)
                notes.Add("No invoice email for " + string.Join(", ", skipped.Distinct().Take(8)) + ".");
            if (skippedNoPdf.Count > 0)
                notes.Add("No invoice PDF for " + string.Join(", ", skippedNoPdf.Distinct().Take(8)) + ".");
            if (failed.Count > 0)
                notes.Add(string.Join(" ", failed.Take(4)));
            TempData["Error"] = string.Join(" ", notes);
        }
        else if (sent == 0)
            TempData["Error"] = "No reminders were sent.";

        return RedirectToAction(nameof(Outstanding), new { search, weeks, age });
    }

    public async Task<IActionResult> Remind(int invoiceId, string? search, int? weeks, string? age, CancellationToken cancellationToken)
    {
        var invoice = await _reminderTemplates.FindOutstandingAsync(invoiceId, cancellationToken);
        if (invoice == null)
            return NotFound();

        var current = await _reminderTemplates.GetCurrentAsync(cancellationToken);
        var data = InvoiceReminderMerge.FromInvoice(invoice);
        var model = await BuildReminderComposeAsync(invoice, search, weeks, age, cancellationToken);
        model.Subject = InvoiceReminderMerge.Apply(current.Subject, data);
        model.Body = InvoiceReminderMerge.Apply(current.Body, data);
        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> PreviewReminder(InvoiceReminderComposeViewModel model, CancellationToken cancellationToken)
    {
        var invoice = await _reminderTemplates.FindOutstandingAsync(model.InvoiceId, cancellationToken);
        if (invoice == null)
            return NotFound();

        var compose = await BuildReminderComposeAsync(invoice, model.Search, model.Weeks, model.Age, cancellationToken);
        compose.Subject = model.Subject;
        compose.Body = model.Body;
        var errors = InvoiceReminderMerge.Validate(model.Subject, model.Body);
        foreach (var error in errors)
            ModelState.AddModelError(string.Empty, error);
        if (errors.Count == 0)
        {
            var data = InvoiceReminderMerge.FromInvoice(invoice);
            compose.HasPreview = true;
            compose.PreviewSubject = InvoiceReminderMerge.Apply(model.Subject, data);
            compose.PreviewBody = InvoiceReminderMerge.Apply(model.Body, data);
        }

        return View("Remind", compose);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SendReminder(InvoiceReminderComposeViewModel model, CancellationToken cancellationToken)
    {
        var invoice = await _reminderTemplates.FindOutstandingAsync(model.InvoiceId, cancellationToken);
        if (invoice == null)
            return NotFound();

        var errors = InvoiceReminderMerge.Validate(model.Subject, model.Body);
        if (errors.Count > 0)
        {
            var compose = await BuildReminderComposeAsync(invoice, model.Search, model.Weeks, model.Age, cancellationToken);
            compose.Subject = model.Subject;
            compose.Body = model.Body;
            foreach (var error in errors)
                ModelState.AddModelError(string.Empty, error);
            return View("Remind", compose);
        }

        var contacts = await _context.Contacts.AsNoTracking()
            .Where(contact => contact.CustomerId == invoice.CustomerId)
            .ToListAsync(cancellationToken);
        var addresses = BillingContactHelper.ReminderAddresses(contacts, invoice.Customer.Email);
        if (addresses.To.Count == 0 || !_mailgunOptions.IsConfigured)
        {
            TempData["Error"] = addresses.To.Count == 0
                ? "No contact is marked to receive invoices."
                : "Mailgun is not configured.";
            return RedirectToAction(nameof(Remind), new { invoiceId = invoice.Id, search = model.Search, weeks = model.Weeks, age = model.Age });
        }

        var data = InvoiceReminderMerge.FromInvoice(invoice);
        var pdf = await InvoiceReminderPdf.TryReadAsync(_context, _invoicePdfs, invoice.Id, cancellationToken);
        if (pdf.Bytes is not { Length: > 0 })
        {
            TempData["Error"] = "No saved invoice PDF to attach.";
            return RedirectToAction(nameof(Remind), new { invoiceId = invoice.Id, search = model.Search, weeks = model.Weeks, age = model.Age });
        }

        var sent = await _mailgun.SendReminderAsync(
            addresses.To,
            InvoiceReminderMerge.Apply(model.Subject, data),
            InvoiceReminderMerge.Apply(model.Body, data),
            pdf.Bytes,
            pdf.FileName,
            addresses.Cc,
            [addresses.Bcc],
            cancellationToken);
        if (!sent.Success)
        {
            TempData["Error"] = sent.ErrorMessage ?? "The reminder could not be sent.";
            return RedirectToAction(nameof(Remind), new { invoiceId = invoice.Id, search = model.Search, weeks = model.Weeks, age = model.Age });
        }

        await LogReminderSentAsync(
            invoice,
            addresses.To,
            addresses.Cc,
            addresses.Bcc,
            pdf.FileName,
            InvoiceReminderMerge.Apply(model.Subject, data),
            cancellationToken);
        TempData["Message"] = $"Sent a reminder to {string.Join(", ", sent.Recipients)} with {pdf.FileName} attached. The Admin template was not changed.";
        return RedirectToAction(nameof(Outstanding), new { search = model.Search, weeks = model.Weeks, age = model.Age });
    }

    private async Task LogReminderSentAsync(
        BillingRunInvoice invoice,
        IReadOnlyList<string> to,
        IReadOnlyList<string> cc,
        string bcc,
        string? pdfFileName,
        string subject,
        CancellationToken cancellationToken)
    {
        var tracked = await _context.BillingRunInvoices.FirstAsync(item => item.Id == invoice.Id, cancellationToken);
        var sentAt = DateTime.UtcNow;
        tracked.ReminderSentAt = sentAt;
        tracked.ReminderSentTo = InvoiceReminderLog.RecipientSummary(to);
        var contacts = await _context.Contacts.AsNoTracking()
            .Where(contact => contact.CustomerId == invoice.CustomerId)
            .ToListAsync(cancellationToken);
        var actor = User.Identity?.Name?.Trim();
        if (actor is { Length: > 100 })
            actor = actor[..100];
        _context.CustomerNotes.Add(new CustomerNote
        {
            CustomerId = invoice.CustomerId,
            Kind = CustomerNoteKind.Note,
            Status = CustomerNoteStatus.Done,
            Body = InvoiceReminderLog.ActivityBody(subject, sentAt, InvoiceReminderLog.SentToLine(contacts, to), cc, bcc, pdfFileName),
            CreatedAt = sentAt,
            CreatedBy = string.IsNullOrWhiteSpace(actor) ? null : actor
        });
        await _context.SaveChangesAsync(cancellationToken);
    }

    private async Task<InvoiceReminderComposeViewModel> BuildReminderComposeAsync(
        BillingRunInvoice invoice,
        string? search,
        int? weeks,
        string? age,
        CancellationToken cancellationToken)
    {
        var contacts = await _context.Contacts.AsNoTracking()
            .Where(contact => contact.CustomerId == invoice.CustomerId)
            .ToListAsync(cancellationToken);
        var addresses = BillingContactHelper.ReminderAddresses(contacts, invoice.Customer.Email);
        var pdf = await InvoiceReminderPdf.TryReadAsync(_context, _invoicePdfs, invoice.Id, cancellationToken);
        var blocked = pdf.Bytes is not { Length: > 0 }
            ? "No saved invoice PDF to attach."
            : !_mailgunOptions.IsConfigured
                ? "Mailgun is not configured."
                : addresses.To.Count == 0
                    ? "No contact is marked to receive invoices."
                    : null;
        return new InvoiceReminderComposeViewModel
        {
            InvoiceId = invoice.Id,
            CustomerName = invoice.Customer.CustomerName,
            PeriodLabel = BillingDueCalculator.PeriodLabel(invoice.BillingRun.Year, invoice.BillingRun.Month),
            WaveInvoiceNumber = invoice.WaveInvoiceNumber,
            Amount = invoice.TotalAmount,
            Recipients = addresses.To.Count == 0 ? "None" : string.Join(", ", addresses.To),
            To = addresses.To.Count == 0 ? "None" : string.Join(", ", addresses.To),
            Cc = addresses.Cc.Count == 0 ? "None" : string.Join(", ", addresses.Cc),
            Bcc = addresses.Bcc,
            CanSend = blocked == null,
            SendBlockedReason = blocked,
            HasPdf = pdf.Bytes is { Length: > 0 },
            PdfFileName = pdf.FileName,
            LastReminder = invoice.ReminderSentAt == null
                ? null
                : InvoiceReminderLog.SentLabel(invoice.ReminderSentAt.Value, invoice.ReminderSentTo),
            MailgunConfigured = _mailgunOptions.IsConfigured,
            LogoUrl = string.IsNullOrWhiteSpace(_mailgunOptions.LogoUrl)
                ? "https://ad-rack.com/wp-content/uploads/2020/10/Ad-Rack-logo-lg.png"
                : _mailgunOptions.LogoUrl.Trim(),
            Search = search,
            Weeks = weeks,
            Age = age
        };
    }

    public async Task<IActionResult> ContractEndDates()
    {
        var asOf = DateOnly.FromDateTime(DateTime.Today);
        var contracts = await _context.CustomerContracts
            .AsNoTracking()
            .Include(c => c.Customer)
            .Where(c => c.ContractEndDate != null)
            .OrderBy(c => c.ContractEndDate)
            .ThenBy(c => c.Customer.CustomerName)
            .ThenBy(c => c.ContractName)
            .ToListAsync();
        var proposals = await _context.CustomerContracts
            .AsNoTracking()
            .Include(c => c.Customer)
            .Where(c => c.IsProposal)
            .OrderByDescending(c => c.Id)
            .ToListAsync();

        var model = new ContractEndDatesPageViewModel
        {
            AsOf = asOf,
            Proposals = proposals.Select(contract => new ContractProposalRow
            {
                CustomerId = contract.CustomerId,
                CustomerName = contract.Customer.CustomerName,
                ContractId = contract.Id,
                ContractName = contract.ContractName
            }).ToList(),
            Rows = contracts
                .Select(contract =>
                {
                    var endDate = contract.ContractEndDate!.Value;
                    return new ContractEndDateRow
                    {
                        CustomerId = contract.CustomerId,
                        CustomerName = contract.Customer.CustomerName,
                        ContractId = contract.Id,
                        ContractName = contract.ContractName,
                        IsProposal = contract.IsProposal,
                        TermLabel = BillingTermDisplay.Label(contract),
                        EndDate = endDate,
                        NextBillDate = contract.NextBillDate,
                        DaysUntilEnd = endDate.DayNumber - asOf.DayNumber
                    };
                })
                .ToList()
        };

        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult WaveOAuthSaveCredentials(string? clientId, string? clientSecret, int? year, int? month)
    {
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret))
        {
            TempData["Error"] = "Paste both the Wave Client ID and Client Secret, then save.";
            return RedirectToBilling(year, month);
        }

        HttpContext.Session.SetString(WaveSessionService.ClientIdKey, clientId.Trim());
        HttpContext.Session.SetString(WaveSessionService.ClientSecretKey, clientSecret.Trim());
        TempData["Message"] = "Wave app credentials saved. Click Connect to Wave.";
        return RedirectToBilling(year, month);
    }

    public IActionResult WaveOAuthStart(int? year, int? month)
    {
        var (clientId, clientSecret) = WaveAppCredentials();
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret))
        {
            TempData["Error"] = "Paste the Wave Client ID and Client Secret, then Connect to Wave.";
            return RedirectToBilling(year, month);
        }

        var state = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        HttpContext.Session.SetString(WaveSessionService.StateKey, state);
        if (year is > 0)
            HttpContext.Session.SetString("WaveOAuthReturnYear", year.Value.ToString());
        if (month is >= 1 and <= 12)
            HttpContext.Session.SetString("WaveOAuthReturnMonth", month.Value.ToString());
        return Redirect(_waveApi.BuildAuthorizationUrl(WaveOAuthRedirectUri(), state, clientId: clientId));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult WaveOAuthDisconnect(int? year, int? month)
    {
        ClearWaveLogin();
        TempData["Message"] = "Disconnected from Wave.";
        return RedirectToBilling(year, month);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult WaveOAuthResetBusiness(int? year, int? month)
    {
        ClearWaveLogin();
        TempData["Message"] = "Wave business connection was reset. Connect to Wave, then send invoices again.";
        if (_waveSession.IsOAuthConfigured)
            return RedirectToAction(nameof(WaveOAuthStart), new { year, month });
        return RedirectToBilling(year, month);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateOnSend(int year, int month, int customerContractId)
    {
        if (WaveDisconnectedRedirect(year, month) is { } blocked)
            return blocked;

        var (success, message, _) = await _billingService.CreateOnSendAsync(year, month, customerContractId);
        if (WaveSessionService.IsSessionExpiredMessage(message))
        {
            TempData["WaveSessionExpired"] = true;
        }
        else if (success)
        {
            TempData["Message"] = message;
        }
        else
        {
            TempData["Error"] = message;
        }

        return RedirectToAction(nameof(Index), new { year, month });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateOnSendBatch(int year, int month, List<int>? customerContractIds)
    {
        var ids = (customerContractIds ?? new List<int>()).Where(id => id > 0).Distinct().ToList();
        if (ids.Count == 0)
        {
            TempData["Error"] = "Select at least one due contract to send.";
            return RedirectToAction(nameof(Index), new { year, month });
        }

        if (WaveDisconnectedRedirect(year, month) is { } blocked)
            return blocked;

        var sentIds = new List<int>();
        var failed = new List<string>();
        foreach (var contractId in ids)
        {
            var (success, message, _) = await _billingService.CreateOnSendAsync(year, month, contractId);
            if (WaveSessionService.IsSessionExpiredMessage(message))
            {
                TempData["WaveSessionExpired"] = true;
                if (sentIds.Count > 0)
                {
                    TempData["Message"] = $"Sent {sentIds.Count} invoice(s) before the Wave session expired. Download the combined PDF.";
                    await RememberBatchPdfAsync(sentIds);
                }
                return RedirectToAction(nameof(Index), new { year, month });
            }

            if (success)
                sentIds.Add(contractId);
            else
                failed.Add(message);
        }

        if (sentIds.Count > 0)
        {
            await RememberBatchPdfAsync(sentIds);
            TempData["Message"] = failed.Count == 0
                ? $"Sent {sentIds.Count} invoice(s) to Wave. Downloading one combined PDF."
                : $"Sent {sentIds.Count} invoice(s). {failed.Count} failed: {string.Join(" ", failed.Take(3))}";
        }
        else
            TempData["Error"] = failed.Count > 0 ? string.Join(" ", failed.Take(3)) : "No invoices were sent.";

        return RedirectToAction(nameof(Index), new { year, month });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RegenerateInvoicePdfs(int year, int month)
    {
        var (saved, failed, message) = await _billingService.RegenerateInvoicePdfsAsync(year, month);
        if (failed > 0 && saved == 0)
            TempData["Error"] = message;
        else
            TempData["Message"] = message;

        return RedirectToAction(nameof(Index), new { year, month });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ResetInvoice(int year, int month, int invoiceId)
    {
        var (success, message) = await _billingService.ResetInvoiceForResendAsync(invoiceId);
        if (success)
            TempData["Message"] = message;
        else
            TempData["Error"] = message;

        return RedirectToAction(nameof(Index), new { year, month });
    }

    public async Task<IActionResult> InvoicePdf(int invoiceId)
    {
        var invoice = await _context.BillingRunInvoices
            .AsNoTracking()
            .Include(i => i.Lines)
            .FirstOrDefaultAsync(i => i.Id == invoiceId);
        if (invoice == null)
            return NotFound();

        var contractIds = invoice.Lines.Select(l => l.CustomerContractId).Distinct().ToList();
        var contracts = await _context.CustomerContracts
            .AsNoTracking()
            .Where(c => contractIds.Contains(c.Id))
            .Select(c => new { c.Id, c.WaveInvoicePdfPath, c.WaveInvoiceNumber })
            .ToListAsync();

        var path = _invoicePdfs.ResolveReminderFile(
            invoice.WaveInvoiceNumber,
            contracts.Select(contract => new ReminderPdfSource(contract.Id, contract.WaveInvoicePdfPath, contract.WaveInvoiceNumber)));
        if (path == null)
            return NotFound();

        return PhysicalFile(
            path,
            "application/pdf",
            InvoicePdfStorageService.DownloadFileName(invoice.WaveInvoiceNumber, path));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DownloadPdfs(
        int year,
        int month,
        List<int>? customerContractIds,
        List<int>? invoiceIds,
        string? downloadSelected)
    {
        if (string.IsNullOrWhiteSpace(downloadSelected))
            invoiceIds = null;

        var files = await CollectInvoicePdfsAsync(year, month, customerContractIds, invoiceIds);
        if (files.Count == 0)
        {
            TempData["Error"] = customerContractIds is { Count: > 0 } || invoiceIds is { Count: > 0 }
                ? "None of the selected invoices have a saved PDF yet."
                : "No invoice PDFs are saved for this billing period.";
            return RedirectToAction(nameof(Index), new { year, month });
        }

        return CombinedPdfResult(year, month, files);
    }

    [HttpGet]
    public async Task<IActionResult> CombinedPdf(int year, int month)
    {
        var files = await CollectInvoicePdfsAsync(year, month, null, null);
        if (files.Count == 0)
        {
            TempData["Error"] = "No invoice PDFs are saved for this billing period.";
            return RedirectToAction(nameof(Index), new { year, month });
        }

        return CombinedPdfResult(year, month, files);
    }

    private IActionResult CombinedPdfResult(
        int year,
        int month,
        List<(string Path, string EntryName)> files)
    {
        byte[] bytes;
        try
        {
            bytes = _invoicePdfs.Merge(files.Select(f => f.Path).ToList());
        }
        catch (Exception ex)
        {
            TempData["Error"] = $"Could not combine invoice PDFs: {ex.Message}";
            return RedirectToAction(nameof(Index), new { year, month });
        }

        var period = BillingDueCalculator.PeriodLabel(year, month).Replace(' ', '-');
        return File(bytes, "application/pdf", $"AdRack-invoices-{period}.pdf");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkInvoiceReceived(
        int year,
        int month,
        int invoiceId,
        DateOnly? receivedDate,
        string? waveInvoiceNumber,
        string? returnTo = null,
        string? search = null,
        int? weeks = null,
        string? age = null,
        int? customerId = null)
    {
        if (WaveDisconnectedRedirect(year, month, returnTo, search, weeks, age, customerId) is { } blocked)
            return blocked;

        var (success, message) = await _billingService.UpdateInvoiceWaveStatusAsync(
            invoiceId,
            BillingRunInvoiceStatus.Received,
            waveInvoiceNumber,
            receivedDate: receivedDate ?? DateOnly.FromDateTime(DateTime.Today));

        if (WaveSessionService.IsSessionExpiredMessage(message))
            TempData["WaveSessionExpired"] = true;
        else if (success)
            TempData["Message"] = message;
        else
            TempData["Error"] = message;

        return RedirectAfterInvoiceChange(year, month, returnTo, search, weeks, age, customerId);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateInvoiceStatus(
        int year,
        int month,
        int invoiceId,
        string status,
        string? waveInvoiceNumber,
        DateOnly? receivedDate,
        string? returnTo = null,
        string? search = null,
        int? weeks = null,
        string? age = null,
        int? customerId = null)
    {
        if (!WaveInvoiceStatuses.TryParse(status, out var parsed))
        {
            TempData["Error"] = "Status must be Submitted, Received, or Canceled.";
            return RedirectAfterInvoiceChange(year, month, returnTo, search, weeks, age, customerId);
        }

        if (parsed == BillingRunInvoiceStatus.Received
            && WaveDisconnectedRedirect(year, month, returnTo, search, weeks, age, customerId) is { } blocked)
            return blocked;

        var (success, message) = await _billingService.UpdateInvoiceWaveStatusAsync(
            invoiceId,
            parsed,
            waveInvoiceNumber,
            receivedDate: receivedDate);

        if (WaveSessionService.IsSessionExpiredMessage(message))
            TempData["WaveSessionExpired"] = true;
        else if (success)
            TempData["Message"] = message;
        else
            TempData["Error"] = message;

        return RedirectAfterInvoiceChange(year, month, returnTo, search, weeks, age, customerId);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Prepare(int year, int month)
    {
        try
        {
            var run = await _billingService.PrepareRunAsync(year, month);
            TempData["Message"] = $"Prepared {run.Invoices.Count} invoices for {BillingDueCalculator.PeriodLabel(year, month)}.";
        }
        catch (Exception ex)
        {
            if (WaveSessionService.IsSessionExpiredMessage(ex.Message))
                TempData["WaveSessionExpired"] = true;
            else
                TempData["Error"] = ex.Message;
        }

        return RedirectToAction(nameof(Index), new { year, month });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SendToWave(int year, int month)
    {
        if (WaveDisconnectedRedirect(year, month) is { } blocked)
            return blocked;

        try
        {
            var run = await _billingService.GetRunAsync(year, month);
            if (run == null)
                run = await _billingService.PrepareRunAsync(year, month);

            run = await _billingService.SubmitRunAsync(run.Id);
            TempData["Message"] = run.Status switch
            {
                BillingRunStatus.Submitted => $"Sent {run.Invoices.Count(i => i.Status == BillingRunInvoiceStatus.Submitted)} invoice(s) to Wave.",
                BillingRunStatus.PartiallySubmitted => "Some invoices were sent to Wave. Retry failed invoices below.",
                BillingRunStatus.Failed => "Wave submission failed. Check errors below and retry.",
                _ => "Billing updated."
            };
        }
        catch (Exception ex)
        {
            if (WaveSessionService.IsSessionExpiredMessage(ex.Message))
                TempData["WaveSessionExpired"] = true;
            else
                TempData["Error"] = ex.Message;
        }

        return RedirectToAction(nameof(Index), new { year, month });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Retry(int year, int month)
    {
        if (WaveDisconnectedRedirect(year, month) is { } blocked)
            return blocked;

        var run = await _billingService.GetRunAsync(year, month);
        if (run == null)
            return RedirectToAction(nameof(Index), new { year, month });

        try
        {
            run = await _billingService.SubmitRunAsync(run.Id);
            TempData["Message"] = run.Status switch
            {
                BillingRunStatus.Submitted => "All remaining invoices sent to Wave.",
                BillingRunStatus.PartiallySubmitted => "Some invoices still failed. Review errors below.",
                _ => "Retry completed."
            };
        }
        catch (Exception ex)
        {
            if (WaveSessionService.IsSessionExpiredMessage(ex.Message))
                TempData["WaveSessionExpired"] = true;
            else
                TempData["Error"] = ex.Message;
        }

        return RedirectToAction(nameof(Index), new { year, month });
    }

    private async Task<List<MissingBillingContactAlert>> GetMissingBillingContactsAsync(
        IReadOnlyList<DueContractSummary> dueContracts)
    {
        var customerIds = dueContracts.Select(c => c.CustomerId).Distinct().ToList();
        if (customerIds.Count == 0)
            return new List<MissingBillingContactAlert>();

        var contacts = await _context.Contacts
            .AsNoTracking()
            .Where(c => customerIds.Contains(c.CustomerId))
            .ToListAsync();

        var contactsByCustomer = contacts
            .GroupBy(c => c.CustomerId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var customerEmails = await _context.Customers
            .AsNoTracking()
            .Where(c => customerIds.Contains(c.Id))
            .Select(c => new { c.Id, c.Email, c.InvoiceReceiptMethod })
            .ToDictionaryAsync(c => c.Id);

        return dueContracts
            .GroupBy(c => new { c.CustomerId, c.CustomerName })
            .Select(g =>
            {
                contactsByCustomer.TryGetValue(g.Key.CustomerId, out var customerContacts);
                customerEmails.TryGetValue(g.Key.CustomerId, out var customer);
                var contactsForCustomer = customerContacts ?? new List<Contact>();
                var issue = BillingContactHelper.MissingReason(contactsForCustomer);
                var emailWarning = customer != null && customer.InvoiceReceiptMethod.IncludesEmail()
                    ? BillingContactHelper.MissingEmailReason(contactsForCustomer, customer.Email)
                    : null;
                if (issue == null && emailWarning == null)
                    return null;

                return new MissingBillingContactAlert
                {
                    CustomerId = g.Key.CustomerId,
                    CustomerName = g.Key.CustomerName,
                    Issue = issue ?? emailWarning!,
                    IsEmailWarning = issue == null,
                    DueContractCount = g.Count(),
                    DueAmount = g.Sum(c => c.Amount)
                };
            })
            .Where(a => a != null)
            .Select(a => a!)
            .OrderBy(a => a.CustomerName)
            .ToList();
    }

    private async Task ApplyInvoicePdfAvailabilityAsync(BillingPageViewModel model)
    {
        var contractIds = model.SubmittedInvoices
            .SelectMany(i => i.Lines.Select(l => l.CustomerContractId))
            .Concat(model.DueContracts.Select(d => d.CustomerContractId))
            .Distinct()
            .ToList();
        if (contractIds.Count == 0)
        {
            model.ContractsWithInvoicePdf = new HashSet<int>();
            model.InvoicesWithInvoicePdf = new HashSet<int>();
            return;
        }

        var contracts = await _context.CustomerContracts
            .AsNoTracking()
            .Where(c => contractIds.Contains(c.Id))
            .Select(c => new { c.Id, c.WaveInvoicePdfPath, c.WaveInvoiceNumber })
            .ToListAsync();

        var byId = contracts.ToDictionary(c => c.Id);
        model.ContractsWithInvoicePdf = contracts
            .Where(c => _invoicePdfs.ResolveFilePath(c.WaveInvoicePdfPath, c.WaveInvoiceNumber, c.Id) != null)
            .Select(c => c.Id)
            .ToHashSet();

        var invoicesWithPdf = new HashSet<int>();
        foreach (var invoice in model.SubmittedInvoices)
        {
            if (string.IsNullOrWhiteSpace(invoice.WaveInvoiceNumber))
            {
                invoice.WaveInvoiceNumber = invoice.Lines
                    .Select(l => byId.GetValueOrDefault(l.CustomerContractId)?.WaveInvoiceNumber)
                    .FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
            }

            var hasPdf = invoice.Lines.Any(l => model.ContractsWithInvoicePdf.Contains(l.CustomerContractId))
                || _invoicePdfs.ResolveFilePath(null, invoice.WaveInvoiceNumber) != null;
            if (hasPdf)
                invoicesWithPdf.Add(invoice.Id);
        }

        model.InvoicesWithInvoicePdf = invoicesWithPdf;
    }

    private async Task<List<(string Path, string EntryName)>> CollectInvoicePdfsAsync(
        int year,
        int month,
        List<int>? customerContractIds,
        List<int>? invoiceIds)
    {
        var contractFilter = (customerContractIds ?? new List<int>()).Where(id => id > 0).Distinct().ToList();
        var invoiceFilter = (invoiceIds ?? new List<int>()).Where(id => id > 0).Distinct().ToList();
        var files = new List<(string Path, string EntryName)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (contractFilter.Count > 0)
        {
            var contracts = await _context.CustomerContracts
                .AsNoTracking()
                .Include(c => c.Customer)
                .Where(c => contractFilter.Contains(c.Id))
                .OrderBy(c => c.Customer.CustomerName)
                .ThenBy(c => c.ContractName)
                .ToListAsync();
            foreach (var contract in contracts)
                TryAddPdf(files, seen, contract.WaveInvoicePdfPath, contract.WaveInvoiceNumber, contract.Id, contract.Customer.CustomerName);
            return files;
        }

        var invoices = await _billingService.GetSubmittedInvoicesAsync(year, month);
        if (invoiceFilter.Count > 0)
            invoices = invoices.Where(i => invoiceFilter.Contains(i.Id)).ToList();

        var contractIds = invoices.SelectMany(i => i.Lines.Select(l => l.CustomerContractId)).Distinct().ToList();
        var billedContracts = await _context.CustomerContracts
            .AsNoTracking()
            .Where(c => contractIds.Contains(c.Id))
            .Select(c => new { c.Id, c.WaveInvoicePdfPath, c.WaveInvoiceNumber })
            .ToListAsync();
        var byId = billedContracts.ToDictionary(c => c.Id);

        foreach (var invoice in invoices)
        {
            var added = false;
            foreach (var line in invoice.Lines)
            {
                if (!byId.TryGetValue(line.CustomerContractId, out var contract))
                    continue;
                added |= TryAddPdf(
                    files,
                    seen,
                    contract.WaveInvoicePdfPath,
                    contract.WaveInvoiceNumber ?? invoice.WaveInvoiceNumber,
                    contract.Id,
                    invoice.Customer.CustomerName);
            }

            if (!added)
                TryAddPdf(files, seen, null, invoice.WaveInvoiceNumber, invoice.Id, invoice.Customer.CustomerName);
        }

        return files;
    }

    private bool TryAddPdf(
        List<(string Path, string EntryName)> files,
        HashSet<string> seenPaths,
        string? storedFileName,
        string? invoiceNumber,
        int id,
        string customerName)
    {
        var path = _invoicePdfs.ResolveFilePath(storedFileName, invoiceNumber, id);
        if (path == null || !seenPaths.Add(path))
            return false;

        files.Add((path, customerName));
        return true;
    }

    private async Task RememberBatchPdfAsync(IReadOnlyList<int> contractIds)
    {
        if (contractIds.Count == 0)
            return;

        var contracts = await _context.CustomerContracts
            .AsNoTracking()
            .Where(c => contractIds.Contains(c.Id))
            .Select(c => new { c.Id, c.WaveInvoicePdfPath, c.WaveInvoiceNumber })
            .ToListAsync();

        var withPdf = contracts
            .Where(c => _invoicePdfs.ResolveFilePath(c.WaveInvoicePdfPath, c.WaveInvoiceNumber, c.Id) != null)
            .Select(c => c.Id)
            .ToList();
        if (withPdf.Count == 0)
            return;

        TempData["BatchPdfContractIds"] = string.Join(",", withPdf);
    }

    private IActionResult RedirectToBilling(int? year, int? month) =>
        RedirectToAction(nameof(Index), new { year, month });

    private IActionResult? WaveDisconnectedRedirect(
        int year,
        int month,
        string? returnTo = null,
        string? search = null,
        int? weeks = null,
        string? age = null,
        int? customerId = null)
    {
        if (_waveSession.IsReady && !_waveSession.NeedsBusinessReset)
            return null;

        if (_waveSession.NeedsBusinessReset)
            TempData["WaveSessionExpired"] = true;

        TempData["Error"] = _waveSession.NeedsBusinessReset
            ? "Wave session expired. Reset Wave, then try again."
            : "Connect to Wave before sending or receiving invoices.";

        return RedirectAfterInvoiceChange(year, month, returnTo, search, weeks, age, customerId);
    }

    private IActionResult RedirectAfterInvoiceChange(
        int year,
        int month,
        string? returnTo,
        string? search,
        int? weeks,
        string? age = null,
        int? customerId = null)
    {
        if (string.Equals(returnTo, nameof(Outstanding), StringComparison.OrdinalIgnoreCase))
            return RedirectToAction(nameof(Outstanding), new { search, weeks, age });

        if (string.Equals(returnTo, "CustomerDetails", StringComparison.OrdinalIgnoreCase) && customerId.HasValue)
            return RedirectToAction("Details", "Customers", new { id = customerId.Value, tab = "billings" });

        return RedirectToAction(nameof(Index), new { year, month });
    }

    private async Task<List<BillingRunInvoice>> SelectedOutstandingAsync(IReadOnlyList<int> ids)
    {
        var asOf = DateOnly.FromDateTime(DateTime.Today);
        return (await _billingService.GetUnreceivedInvoicesAsync())
            .Where(invoice => ids.Contains(invoice.Id))
            .OrderByDescending(invoice => DaysLate(invoice, asOf))
            .ThenBy(invoice => invoice.Customer.CustomerName)
            .ThenByDescending(invoice => invoice.Id)
            .ToList();
    }

    private async Task<List<(string Path, string EntryName)>> CollectOutstandingInvoicePdfsAsync(
        IReadOnlyList<BillingRunInvoice> invoices)
    {
        var files = new List<(string Path, string EntryName)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var contractIds = invoices.SelectMany(invoice => invoice.Lines.Select(line => line.CustomerContractId)).Distinct().ToList();
        var contracts = await _context.CustomerContracts
            .AsNoTracking()
            .Where(contract => contractIds.Contains(contract.Id))
            .Select(contract => new { contract.Id, contract.WaveInvoicePdfPath, contract.WaveInvoiceNumber })
            .ToListAsync();
        var byId = contracts.ToDictionary(contract => contract.Id);

        foreach (var invoice in invoices)
        {
            var added = false;
            foreach (var line in invoice.Lines)
            {
                if (!byId.TryGetValue(line.CustomerContractId, out var contract))
                    continue;
                added |= TryAddPdf(
                    files,
                    seen,
                    contract.WaveInvoicePdfPath,
                    contract.WaveInvoiceNumber ?? invoice.WaveInvoiceNumber,
                    contract.Id,
                    invoice.Customer.CustomerName);
            }

            if (!added)
                TryAddPdf(files, seen, null, invoice.WaveInvoiceNumber, invoice.Id, invoice.Customer.CustomerName);
        }

        return files;
    }

    private static int DaysLate(BillingRunInvoice invoice, DateOnly asOf)
    {
        var invoiceDate = new DateOnly(invoice.BillingRun.Year, invoice.BillingRun.Month, 1);
        return Math.Max(0, asOf.DayNumber - invoiceDate.DayNumber);
    }

    private static string PastDuePdfFileName(string? age) => age switch
    {
        OutstandingInvoicesPageViewModel.AgeUnder30 => "AdRack-past-due-under-30.pdf",
        OutstandingInvoicesPageViewModel.Age30To60 => "AdRack-past-due-30-to-60.pdf",
        OutstandingInvoicesPageViewModel.AgeOver60 => "AdRack-past-due-over-60.pdf",
        _ => "AdRack-past-due-invoices.pdf"
    };

    private async Task<HashSet<int>> OutstandingInvoicePdfIdsAsync(IReadOnlyList<BillingRunInvoice> invoices)
    {
        var contractIds = invoices.SelectMany(i => i.Lines.Select(l => l.CustomerContractId)).Distinct().ToList();
        if (contractIds.Count == 0)
            return new HashSet<int>();

        var contracts = await _context.CustomerContracts
            .AsNoTracking()
            .Where(c => contractIds.Contains(c.Id))
            .Select(c => new { c.Id, c.WaveInvoicePdfPath, c.WaveInvoiceNumber })
            .ToListAsync();
        var withPdf = contracts
            .Where(c => _invoicePdfs.ResolveFilePath(c.WaveInvoicePdfPath, c.WaveInvoiceNumber, c.Id) != null)
            .Select(c => c.Id)
            .ToHashSet();

        return invoices
            .Where(invoice =>
                invoice.Lines.Any(l => withPdf.Contains(l.CustomerContractId))
                || _invoicePdfs.ResolveFilePath(null, invoice.WaveInvoiceNumber) != null)
            .Select(i => i.Id)
            .ToHashSet();
    }

    private void ClearWaveLogin()
    {
        HttpContext.Session.Remove(WaveSessionService.TokenKey);
        HttpContext.Session.Remove(WaveSessionService.BusinessIdKey);
        HttpContext.Session.Remove(WaveSessionService.BusinessNameKey);
        HttpContext.Session.Remove(WaveSessionService.StateKey);
        _wavePocTokens.Clear();
    }

    private (string? ClientId, string? ClientSecret) WaveAppCredentials()
    {
        var sessionClientId = HttpContext.Session.GetString(WaveSessionService.ClientIdKey);
        var sessionClientSecret = HttpContext.Session.GetString(WaveSessionService.ClientSecretKey);
        return (
            string.IsNullOrWhiteSpace(sessionClientId) ? _waveOptions.ClientId : sessionClientId,
            string.IsNullOrWhiteSpace(sessionClientSecret) ? _waveOptions.ClientSecret : sessionClientSecret);
    }

    private string WaveOAuthRedirectUri() => _waveOptions.OAuthRedirectUri(Request);

    private static List<int> ParseIdList(string? raw) =>
        (raw ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(value => int.TryParse(value, out var id) ? id : 0)
            .Where(id => id > 0)
            .Distinct()
            .ToList();
}
