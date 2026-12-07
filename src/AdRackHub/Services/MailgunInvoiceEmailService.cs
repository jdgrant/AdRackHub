using System.Net;
using System.Net.Http.Headers;
using System.Net.Mail;
using System.Net.Mime;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Options;

namespace AdRackHub.Services;

public class MailgunInvoiceEmailService
{
    private const string LogoContentId = "ad-rack-logo.png";

    private readonly HttpClient _http;
    private readonly MailgunOptions _options;
    private readonly WaveOptions _wave;
    private readonly string _logoPath;
    private readonly ILogger<MailgunInvoiceEmailService> _logger;

    public MailgunInvoiceEmailService(
        HttpClient http,
        IOptions<MailgunOptions> options,
        IOptions<WaveOptions> wave,
        IWebHostEnvironment environment,
        ILogger<MailgunInvoiceEmailService> logger)
    {
        _http = http;
        _options = options.Value;
        _wave = wave.Value;
        _logoPath = Path.Combine(environment.WebRootPath, "images", "ad-rack-logo.png");
        _logger = logger;
    }

    public async Task<WaveSendResult> SendInvoiceAsync(
        IReadOnlyList<string> toEmails,
        WaveInvoiceResult invoice,
        string? customerName,
        byte[] pdfBytes,
        string pdfFileName,
        CancellationToken cancellationToken = default)
    {
        if (!_options.IsConfigured)
            return WaveSendResult.Failed("Mailgun is not configured.");

        var emails = toEmails
            .Where(email => !string.IsNullOrWhiteSpace(email))
            .Select(email => email.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (emails.Count == 0)
            return WaveSendResult.Failed("No contacts have an email address.");

        if (pdfBytes is not { Length: > 0 })
            return WaveSendResult.Failed("Ad-Rack invoice PDF was not generated.");

        var subject = InvoiceEmailTemplate.Apply(InvoiceEmailSubject(), invoice, customerName);
        var message = InvoiceEmailTemplate.Apply(InvoiceEmailMessage(), invoice, customerName);
        var attachmentName = string.IsNullOrWhiteSpace(pdfFileName)
            ? InvoicePdfStorageService.BuildFileName(invoice.InvoiceNumber)
            : Path.GetFileName(pdfFileName);

        var logoBytes = await ReadLogoBytesAsync(cancellationToken);
        return await DeliverAsync(emails, subject, message, pdfBytes, attachmentName, logoBytes, cancellationToken);
    }

    public async Task<WaveSendResult> SendReminderAsync(
        IReadOnlyList<string> toEmails,
        string subject,
        string message,
        byte[]? pdfBytes = null,
        string? pdfFileName = null,
        IReadOnlyList<string>? ccEmails = null,
        IReadOnlyList<string>? bccEmails = null,
        CancellationToken cancellationToken = default)
    {
        if (!_options.IsConfigured)
            return WaveSendResult.Failed("Mailgun is not configured.");

        var emails = DistinctAddresses(toEmails);
        var cc = DistinctAddresses(ccEmails, emails);
        var bcc = DistinctAddresses(bccEmails, emails.Concat(cc));
        if (emails.Count == 0)
            return WaveSendResult.Failed("Enter at least one recipient.");
        if (string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(message))
            return WaveSendResult.Failed("Enter a subject and message.");

        var attachment = pdfBytes is { Length: > 0 } ? pdfBytes : null;
        var attachmentName = string.IsNullOrWhiteSpace(pdfFileName)
            ? "AdRack-invoice.pdf"
            : Path.GetFileName(pdfFileName);
        var logoBytes = await ReadLogoBytesAsync(cancellationToken);
        return await DeliverAsync(
            emails,
            subject.Trim(),
            message,
            attachment,
            attachmentName,
            logoBytes,
            cancellationToken,
            cc,
            bcc);
    }

    private static List<string> DistinctAddresses(IEnumerable<string>? emails, IEnumerable<string>? alreadyUsed = null)
    {
        var seen = new HashSet<string>(alreadyUsed ?? [], StringComparer.OrdinalIgnoreCase);
        var list = new List<string>();
        foreach (var raw in emails ?? [])
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;
            var email = raw.Trim();
            if (seen.Add(email))
                list.Add(email);
        }

        return list;
    }

    private async Task<WaveSendResult> DeliverAsync(
        IReadOnlyList<string> emails,
        string subject,
        string message,
        byte[]? pdfBytes,
        string attachmentName,
        byte[]? logoBytes,
        CancellationToken cancellationToken,
        IReadOnlyList<string>? ccEmails = null,
        IReadOnlyList<string>? bccEmails = null)
    {
        var smtp = await SendViaSmtpAsync(emails, subject, message, pdfBytes, attachmentName, logoBytes, cancellationToken, ccEmails, bccEmails);
        if (smtp.Success)
            return smtp;

        var domain = ResolveDomain();
        var http = await PostMessageAsync(
            _options.BaseUrl,
            domain,
            emails,
            subject,
            message,
            pdfBytes,
            attachmentName,
            logoBytes,
            cancellationToken,
            ccEmails,
            bccEmails);
        if (http.Success)
            return http;

        if (LooksLikeAuthFailure(http.ErrorMessage)
            && !string.Equals(_options.BaseUrl, "https://api.eu.mailgun.net", StringComparison.OrdinalIgnoreCase))
        {
            http = await PostMessageAsync(
                "https://api.eu.mailgun.net",
                domain,
                emails,
                subject,
                message,
                pdfBytes,
                attachmentName,
                logoBytes,
                cancellationToken,
                ccEmails,
                bccEmails);
            if (http.Success)
                return http;
        }

        var mgDomain = domain.StartsWith("mg.", StringComparison.OrdinalIgnoreCase) ? domain : "mg." + domain;
        if (!string.Equals(mgDomain, domain, StringComparison.OrdinalIgnoreCase))
        {
            http = await PostMessageAsync(
                _options.BaseUrl,
                mgDomain,
                emails,
                subject,
                message,
                pdfBytes,
                attachmentName,
                logoBytes,
                cancellationToken,
                ccEmails,
                bccEmails);
            if (http.Success)
                return http;
        }

        return WaveSendResult.Failed(CombineFailures(smtp.ErrorMessage, http.ErrorMessage));
    }

    private async Task<WaveSendResult> SendViaSmtpAsync(
        IReadOnlyList<string> emails,
        string subject,
        string message,
        byte[]? pdfBytes,
        string attachmentName,
        byte[]? logoBytes,
        CancellationToken cancellationToken,
        IReadOnlyList<string>? ccEmails = null,
        IReadOnlyList<string>? bccEmails = null)
    {
        var host = string.IsNullOrWhiteSpace(_options.SmtpHost) ? "smtp.mailgun.org" : _options.SmtpHost.Trim();
        var user = string.IsNullOrWhiteSpace(_options.SmtpUser) ? FromAddress() : _options.SmtpUser.Trim();
        WaveSendResult? last = null;
        foreach (var port in SmtpPortsToTry())
        {
            last = await SendViaSmtpPortAsync(
                host, port, user, emails, subject, message, pdfBytes, attachmentName, logoBytes, cancellationToken, ccEmails, bccEmails);
            if (last.Success || !IsSmtpConnectionFailure(last.ErrorMessage))
                return last;
            _logger.LogWarning("Mailgun SMTP port {Port} was closed. Trying another port.", port);
        }

        return last ?? WaveSendResult.Failed("Mailgun SMTP failed.");
    }

    private IEnumerable<int> SmtpPortsToTry()
    {
        var configured = _options.SmtpPort > 0 ? _options.SmtpPort : 587;
        yield return configured;
        // Shared hosts often block 587. Mailgun also accepts STARTTLS on 2525.
        if (configured != 2525)
            yield return 2525;
        if (configured != 587)
            yield return 587;
    }

    private async Task<WaveSendResult> SendViaSmtpPortAsync(
        string host,
        int port,
        string user,
        IReadOnlyList<string> emails,
        string subject,
        string message,
        byte[]? pdfBytes,
        string attachmentName,
        byte[]? logoBytes,
        CancellationToken cancellationToken,
        IReadOnlyList<string>? ccEmails = null,
        IReadOnlyList<string>? bccEmails = null)
    {
        try
        {
            using var mail = new MailMessage
            {
                From = new MailAddress(FromAddress(), FromName()),
                Subject = subject,
                Body = message,
                IsBodyHtml = false,
                BodyEncoding = Encoding.UTF8,
                SubjectEncoding = Encoding.UTF8
            };
            foreach (var email in emails)
                mail.To.Add(email);
            foreach (var email in ccEmails ?? [])
                mail.CC.Add(email);
            foreach (var email in bccEmails ?? [])
                mail.Bcc.Add(email);

            using var pdfStream = pdfBytes is { Length: > 0 } ? new MemoryStream(pdfBytes) : null;
            using var attachment = pdfStream == null ? null : new Attachment(pdfStream, attachmentName, "application/pdf");
            if (attachment != null)
                mail.Attachments.Add(attachment);

            using var htmlView = AlternateView.CreateAlternateViewFromString(
                HtmlBody(message, logoBytes is { Length: > 0 }),
                Encoding.UTF8,
                MediaTypeNames.Text.Html);
            MemoryStream? logoStream = null;
            LinkedResource? logo = null;
            if (logoBytes is { Length: > 0 })
            {
                logoStream = new MemoryStream(logoBytes);
                logo = new LinkedResource(logoStream, new ContentType("image/png"))
                {
                    ContentId = LogoContentId,
                    TransferEncoding = TransferEncoding.Base64
                };
                htmlView.LinkedResources.Add(logo);
            }

            mail.AlternateViews.Add(htmlView);

            using var client = new SmtpClient(host, port)
            {
                EnableSsl = true,
                Credentials = new NetworkCredential(user, _options.ApiKey!.Trim()),
                DeliveryMethod = SmtpDeliveryMethod.Network,
                Timeout = 20000
            };

            await client.SendMailAsync(mail, cancellationToken);
            logo?.Dispose();
            if (logoStream != null)
                await logoStream.DisposeAsync();
            if (pdfBytes is { Length: > 0 })
            {
                _logger.LogInformation(
                    "Mailed Ad-Rack invoice PDF {FileName} via Mailgun SMTP port {Port} to {Recipients}.",
                    attachmentName,
                    port,
                    string.Join(", ", emails));
            }
            else
            {
                _logger.LogInformation(
                    "Mailed Ad-Rack message via Mailgun SMTP port {Port} to {Recipients}.",
                    port,
                    string.Join(", ", emails));
            }
            return WaveSendResult.Succeeded(emails);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Mailgun SMTP invoice email failed on port {Port}.", port);
            return WaveSendResult.Failed(DescribeSendFailure(ex));
        }
    }

    private async Task<WaveSendResult> PostMessageAsync(
        string? baseUrl,
        string domain,
        IReadOnlyList<string> emails,
        string subject,
        string message,
        byte[]? pdfBytes,
        string attachmentName,
        byte[]? logoBytes,
        CancellationToken cancellationToken,
        IReadOnlyList<string>? ccEmails = null,
        IReadOnlyList<string>? bccEmails = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, MessagesUrl(baseUrl, domain));
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Basic",
            Convert.ToBase64String(Encoding.ASCII.GetBytes("api:" + _options.ApiKey!.Trim())));

        using var content = new MultipartFormDataContent();
        content.Add(new StringContent(FromHeader()), "from");
        foreach (var email in emails)
            content.Add(new StringContent(email), "to");
        foreach (var email in ccEmails ?? [])
            content.Add(new StringContent(email), "cc");
        foreach (var email in bccEmails ?? [])
            content.Add(new StringContent(email), "bcc");
        content.Add(new StringContent(subject), "subject");
        content.Add(new StringContent(message), "text");
        content.Add(new StringContent(HtmlBody(message, logoBytes is { Length: > 0 })), "html");

        if (logoBytes is { Length: > 0 })
        {
            var logo = new ByteArrayContent(logoBytes);
            logo.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            content.Add(logo, "inline", LogoContentId);
        }

        if (pdfBytes is { Length: > 0 })
        {
            var file = new ByteArrayContent(pdfBytes);
            file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            content.Add(file, "attachment", attachmentName);
        }
        request.Content = content;

        try
        {
            using var response = await _http.SendAsync(request, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var error = ParseMessage(body) ?? $"{(int)response.StatusCode} {response.ReasonPhrase}";
                _logger.LogWarning(
                    "Mailgun HTTP invoice email failed: {Status} {Error}",
                    (int)response.StatusCode,
                    error);
                return WaveSendResult.Failed(error);
            }

            if (pdfBytes is { Length: > 0 })
            {
                _logger.LogInformation(
                    "Mailed Ad-Rack invoice PDF {FileName} via Mailgun HTTP to {Recipients}.",
                    attachmentName,
                    string.Join(", ", emails));
            }
            else
            {
                _logger.LogInformation(
                    "Mailed Ad-Rack message via Mailgun HTTP to {Recipients}.",
                    string.Join(", ", emails));
            }
            return WaveSendResult.Succeeded(emails);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Mailgun HTTP invoice email request failed.");
            return WaveSendResult.Failed(ex.Message);
        }
    }

    private static Uri MessagesUrl(string? baseUrl, string domain)
    {
        var root = string.IsNullOrWhiteSpace(baseUrl) ? "https://api.mailgun.net" : baseUrl.Trim().TrimEnd('/');
        return new Uri($"{root}/v3/{domain}/messages");
    }

    private string ResolveDomain()
    {
        if (!string.IsNullOrWhiteSpace(_options.Domain))
            return _options.Domain.Trim();

        var from = FromAddress();
        var at = from.LastIndexOf('@');
        if (at >= 0 && at < from.Length - 1)
            return from[(at + 1)..].TrimEnd('>');

        return "ad-rack.net";
    }

    private string FromAddress()
    {
        var from = string.IsNullOrWhiteSpace(_options.From) ? "billing@ad-rack.net" : _options.From.Trim();
        var start = from.IndexOf('<');
        var end = from.IndexOf('>');
        if (start >= 0 && end > start)
            return from[(start + 1)..end].Trim();
        return from;
    }

    private string FromName() =>
        string.IsNullOrWhiteSpace(_options.FromName) ? "Ad-Rack Services LLC" : _options.FromName.Trim();

    private string FromHeader()
    {
        var from = FromAddress();
        return $"{FromName()} <{from}>";
    }

    private string InvoiceEmailSubject() =>
        string.IsNullOrWhiteSpace(_wave.InvoiceEmailSubject)
            ? WaveOptions.DefaultInvoiceEmailSubject
            : _wave.InvoiceEmailSubject;

    private string InvoiceEmailMessage() =>
        string.IsNullOrWhiteSpace(_wave.InvoiceEmailMessage)
            ? WaveOptions.DefaultInvoiceEmailMessage
            : _wave.InvoiceEmailMessage;

    private static bool LooksLikeAuthFailure(string? error) =>
        !string.IsNullOrWhiteSpace(error)
        && (error.Contains("401", StringComparison.OrdinalIgnoreCase)
            || error.Contains("Forbidden", StringComparison.OrdinalIgnoreCase)
            || error.Contains("Unauthorized", StringComparison.OrdinalIgnoreCase));

    private async Task<byte[]?> ReadLogoBytesAsync(CancellationToken cancellationToken)
    {
        var url = string.IsNullOrWhiteSpace(_options.LogoUrl)
            ? "https://ad-rack.com/wp-content/uploads/2020/10/Ad-Rack-logo-lg.png"
            : _options.LogoUrl.Trim();
        try
        {
            using var response = await _http.GetAsync(url, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
                if (bytes is { Length: > 0 })
                    return bytes;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogInformation(ex, "Could not download invoice email logo from {LogoUrl}.", url);
        }

        if (File.Exists(_logoPath))
            return await File.ReadAllBytesAsync(_logoPath, cancellationToken);

        return null;
    }

    private static string HtmlBody(string text, bool includeLogo)
    {
        var encoded = Linkify(System.Net.WebUtility.HtmlEncode(text).Replace("\n", "<br>\n", StringComparison.Ordinal));
        var logo = includeLogo
            ? $"<img src=\"cid:{LogoContentId}\" alt=\"Ad-Rack\" width=\"220\" style=\"display:block;margin:0 0 20px 0;border:0;outline:none;text-decoration:none;\">\n"
            : string.Empty;

        return $"""
            <div style="font-family:Arial, Helvetica, sans-serif; font-size:15px; line-height:1.45; color:#111;">
            {logo}<div>{encoded}</div>
            </div>
            """;
    }

    private static string Linkify(string encoded)
    {
        return System.Text.RegularExpressions.Regex.Replace(
            encoded,
            @"https://[^\s<]+",
            match =>
            {
                var href = match.Value.TrimEnd('.', ',', ';');
                return $"<a href=\"{href}\" style=\"color:#2563EB;text-decoration:underline;\">{href}</a>";
            });
    }

    private static string? ParseMessage(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("message", out var message))
                return message.GetString();
        }
        catch (JsonException)
        {
        }

        return body.Trim();
    }

    private static string CombineFailures(string? smtp, string? http)
    {
        var smtpText = smtp?.Trim();
        var httpText = http?.Trim();
        if (string.IsNullOrWhiteSpace(httpText))
            return string.IsNullOrWhiteSpace(smtpText) ? "Mailgun invoice email failed." : smtpText;
        if (string.IsNullOrWhiteSpace(smtpText) || string.Equals(smtpText, httpText, StringComparison.Ordinal))
            return httpText;
        return $"{smtpText} Mailgun API: {httpText}";
    }

    private static string DescribeSendFailure(Exception ex)
    {
        var messages = new List<string>();
        for (var current = ex; current != null; current = current.InnerException)
        {
            var text = current.Message?.Trim();
            if (!string.IsNullOrWhiteSpace(text) && !messages.Contains(text))
                messages.Add(text);
        }

        return messages.Count == 0 ? "Mailgun SMTP failed." : string.Join(" ", messages);
    }

    private static bool IsSmtpConnectionFailure(string? error)
    {
        if (string.IsNullOrWhiteSpace(error))
            return false;

        return error.Contains("connection was closed", StringComparison.OrdinalIgnoreCase)
            || error.Contains("forcibly closed", StringComparison.OrdinalIgnoreCase)
            || error.Contains("actively refused", StringComparison.OrdinalIgnoreCase)
            || error.Contains("timed out", StringComparison.OrdinalIgnoreCase)
            || error.Contains("unable to connect", StringComparison.OrdinalIgnoreCase)
            || error.Contains("no such host", StringComparison.OrdinalIgnoreCase);
    }
}
