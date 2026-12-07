using System.Globalization;
using AdRackHub.Models;

namespace AdRackHub.Services;

public static class InvoiceReminderLog
{
    public static string SentToLine(IEnumerable<Contact> contacts, IReadOnlyList<string> emails)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var contact in contacts)
        {
            if (string.IsNullOrWhiteSpace(contact.Email))
                continue;
            var name = string.IsNullOrWhiteSpace(contact.PersonName) ? contact.Name?.Trim() : contact.PersonName.Trim();
            if (string.IsNullOrWhiteSpace(name))
                continue;
            names.TryAdd(contact.Email.Trim(), name);
        }

        return string.Join(", ", emails.Select(email =>
        {
            var trimmed = email.Trim();
            return names.TryGetValue(trimmed, out var name) ? $"{name} {trimmed}" : trimmed;
        }));
    }

    public static string ActivityBody(
        string subject,
        DateTime sentAtUtc,
        string sentToLine,
        IReadOnlyList<string> cc,
        string bcc,
        string? pdfFileName)
    {
        var when = TimeZoneInfo.ConvertTimeFromUtc(
                DateTime.SpecifyKind(sentAtUtc, DateTimeKind.Utc),
                Eastern())
            .ToString("MMM d, yyyy, h:mm tt", CultureInfo.GetCultureInfo("en-US")) + " ET";
        var lines = new List<string>
        {
            string.IsNullOrWhiteSpace(subject) ? "Invoice reminder" : subject.Trim(),
            $"Sent to {sentToLine} | {when}"
        };
        if (cc.Count > 0)
            lines.Add("CC " + string.Join(", ", cc));
        if (!string.IsNullOrWhiteSpace(bcc))
            lines.Add("BCC " + bcc.Trim());
        if (!string.IsNullOrWhiteSpace(pdfFileName))
            lines.Add("Attached " + pdfFileName.Trim());
        var body = string.Join("\n", lines);
        return body.Length <= 4000 ? body : body[..4000];
    }

    private static TimeZoneInfo Eastern()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
        }
    }

    public static string SentLabel(DateTime sentAtUtc, string? sentTo)
    {
        var when = sentAtUtc.ToLocalTime().ToString("MMM d, yyyy h:mm tt");
        return string.IsNullOrWhiteSpace(sentTo)
            ? $"Reminded {when}."
            : $"Reminded {when} to {sentTo.Trim()}.";
    }

    public static string RecipientSummary(IReadOnlyList<string> to)
    {
        var text = string.Join(", ", to.Where(email => !string.IsNullOrWhiteSpace(email)).Select(email => email.Trim()));
        return text.Length <= 500 ? text : text[..500];
    }
}
