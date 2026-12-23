using System.Globalization;
using AdRackHub.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Options;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace AdRackHub.Services;

public class ContractAgreementPdfGenerator
{
    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");
    private static readonly Color Accent = Color.FromHex("#F5A623");
    private static readonly Color Muted = Color.FromHex("#6B7280");
    private static readonly Color Rule = Color.FromHex("#E5E7EB");
    private static readonly Color LinkBlue = Color.FromHex("#2563EB");

    private readonly WaveOptions _options;
    private readonly string _logoPath;

    public ContractAgreementPdfGenerator(IWebHostEnvironment environment, IOptions<WaveOptions> options)
    {
        _options = options.Value;
        _logoPath = Path.Combine(environment.WebRootPath, "images", "ad-rack-logo.png");
    }

    public byte[] Generate(CustomerContract contract)
    {
        QuestPDF.Settings.License = LicenseType.Community;
        var model = Build(contract);
        return Document.Create(container =>
        {
            container.Page(page => ComposePage(page, model));
        }).GeneratePdf();
    }

    public static string DownloadFileName(CustomerContract contract)
    {
        var customer = Sanitize(contract.Customer?.CustomerName ?? "Contract");
        var products = contract.ContractRoutes
            .Select(cr => RouteProductHelper.FromRouteName(cr.Route?.RouteName))
            .Distinct()
            .ToList();
        var product = products.Count == 1 && products[0] == RouteProduct.RestArea
            ? "Rest Area"
            : products.Count == 1
                ? "Exit"
                : "Ad-Rack";
        var kind = contract.IsProposal ? "Proposal" : "Contract";
        var file = $"{product} {kind} - {customer}";
        if (contract.IsProposal)
        {
            var proposal = Sanitize(contract.ContractName ?? "");
            if (!string.IsNullOrWhiteSpace(proposal)
                && !string.Equals(proposal, customer, StringComparison.OrdinalIgnoreCase))
                file += $" - {proposal}";
        }

        return file + ".pdf";
    }

    public static ContractAgreementPdfModel Build(CustomerContract contract)
    {
        var billingMonths = AnnualBillingHelper.BillingMonths(contract);
        var beginning = contract.ContractStartDate ?? contract.NextBillDate;
        var ending = contract.ContractEndDate;
        var lines = BuildRouteLines(contract);
        var monthlyTotal = lines.Where(l => l.Selected).Sum(l => l.MonthlyAmount);
        var dueMonths = MonthsDueEachBilling(contract);
        return new ContractAgreementPdfModel
        {
            CustomerName = (contract.Customer?.CustomerName ?? contract.ContractName).Trim(),
            MonthlyTotal = monthlyTotal,
            AmountDue = AnnualBillingHelper.MonthlyRateToBillingPeriodAmount(monthlyTotal, dueMonths),
            AmountDueLabel = dueMonths <= 1 ? "Amount due (USD):" : "Amount due each billing:",
            AdvertisingSpaces = contract.AdvertisingSpaces > 0 ? contract.AdvertisingSpaces : 1,
            BeginningLabel = beginning?.ToString("MMMM d, yyyy", Us),
            EndingLabel = ending?.ToString("MMMM d, yyyy", Us),
            BilledPhrase = BillingTermDisplay.BilledPhrase(billingMonths),
            PaidPhrase = BillingTermDisplay.PaidInAdvancePhrase(billingMonths),
            DocumentTitle = contract.IsProposal ? "PROPOSAL" : "CONTRACT",
            DocumentNoun = contract.IsProposal ? "proposal" : "contract",
            IsProposal = contract.IsProposal,
            TermsText = contract.IsProposal ? WaveOptions.DefaultProposalTerms : WaveOptions.DefaultContractTerms,
            EmbedContract = contract.EmbedContract,
            EmbeddedContract = contract.EmbeddedContract,
            RestAreaLines = lines.Where(l => l.Product == RouteProduct.RestArea).ToList(),
            ExitLines = lines.Where(l => l.Product == RouteProduct.Exits).ToList(),
            ServiceMonthNote = ServiceMonthNote(contract.ServiceMonthMask)
        };
    }

    /// <summary>
    /// Service months covered by one billing period. A seasonal contract uses the
    /// period that contains the most active months, so a November start does not
    /// shrink a six-month season down to a single month.
    /// </summary>
    public static int MonthsDueEachBilling(CustomerContract contract)
    {
        var billingMonths = Math.Max(AnnualBillingHelper.BillingMonths(contract), 1);
        var service = SubscribedMonths.GetMonths(contract.ServiceMonthMask).ToHashSet();
        if (service.Count is 0 or 12)
            return billingMonths;

        var best = 0;
        for (var start = 1; start <= 12; start++)
        {
            var count = 0;
            for (var offset = 0; offset < billingMonths; offset++)
            {
                var month = ((start - 1 + offset) % 12) + 1;
                if (service.Contains(month))
                    count++;
            }

            best = Math.Max(best, count);
        }

        var inTerm = ServiceMonthsInsideTerm(contract, service);
        if (inTerm > 0)
            best = Math.Min(best, inTerm);
        return best == 0 ? billingMonths : best;
    }

    private static int ServiceMonthsInsideTerm(CustomerContract contract, HashSet<int> service)
    {
        if (contract.ContractStartDate is not { } start || contract.ContractEndDate is not { } end || end < start)
            return service.Count;

        var count = 0;
        var month = new DateOnly(start.Year, start.Month, 1);
        var last = new DateOnly(end.Year, end.Month, 1);
        while (month <= last)
        {
            if (service.Contains(month.Month))
                count++;
            month = month.AddMonths(1);
        }

        return count;
    }

    /// <summary>
    /// Beginning and end month when the contract does not cover every month.
    /// A full year, or a mask with no months, returns null.
    /// </summary>
    public static string? ServiceMonthNote(int mask)
    {
        var months = SubscribedMonths.GetMonths(mask).ToList();
        if (months.Count is 0 or 12)
            return null;

        var ranges = new List<string>();
        var start = months[0];
        var previous = months[0];
        for (var index = 1; index < months.Count; index++)
        {
            if (months[index] == previous + 1)
            {
                previous = months[index];
                continue;
            }

            ranges.Add(FormatMonthSpan(start, previous));
            start = previous = months[index];
        }

        ranges.Add(FormatMonthSpan(start, previous));
        return "Service months: " + JoinPhrases(ranges) + ".";
    }

    private static string FormatMonthSpan(int start, int end)
    {
        var startName = MonthName(start);
        if (start == end)
            return startName;
        return startName + " through " + MonthName(end);
    }

    private static string MonthName(int month) =>
        new DateOnly(2000, month, 1).ToString("MMMM", Us);

    private static string JoinPhrases(IReadOnlyList<string> phrases)
    {
        if (phrases.Count == 1)
            return phrases[0];
        if (phrases.Count == 2)
            return phrases[0] + " and " + phrases[1];
        return string.Join(", ", phrases.Take(phrases.Count - 1)) + ", and " + phrases[^1];
    }

    private void ComposePage(PageDescriptor page, ContractAgreementPdfModel model)
    {
        page.Size(PageSizes.Letter);
        page.MarginLeft(50);
        page.MarginRight(50);
        page.MarginTop(36);
        page.MarginBottom(40);
        page.DefaultTextStyle(text => text.FontSize(10).FontColor(Colors.Grey.Darken4));
        page.Header().Element(header => ComposeHeader(header, model));
        page.Content().PaddingTop(4).Column(col =>
        {
            col.Item().LineHorizontal(1).LineColor(Rule);
            col.Item().PaddingTop(10).Element(body => DrawPreamble(body, model));
            col.Item().PaddingTop(22).Element(routes => DrawRoutes(routes, model));
            col.Item().AlignRight().Width(290).PaddingTop(10).Column(totals =>
            {
                totals.Item().Row(total =>
                {
                    total.RelativeItem().Text("Monthly total:").Bold().AlignRight();
                    total.ConstantItem(78).Text(model.MonthlyTotal.ToString("C", Us)).AlignRight();
                });
                totals.Item().PaddingTop(4).LineHorizontal(1).LineColor(Rule);
                totals.Item().PaddingTop(6).Row(due =>
                {
                    due.RelativeItem().Text(model.AmountDueLabel).Bold().AlignRight();
                    due.ConstantItem(78).Text(model.AmountDue.ToString("C", Us)).Bold().AlignRight();
                });
            });
            if (!string.IsNullOrWhiteSpace(model.ServiceMonthNote))
            {
                col.Item().PaddingTop(16).Column(notes =>
                {
                    notes.Spacing(4);
                    notes.Item().Text("Notes").FontSize(9).Bold();
                    notes.Item().Text(model.ServiceMonthNote).FontSize(10);
                });
            }
            if (model.UseEmbeddedTerms)
            {
                col.Item().PaddingTop(28).Element(sig => DrawSignatures(sig, model));
                col.Item().PageBreak();
                col.Item().Element(body => DrawEmbeddedContract(body, model.EmbeddedContract!));
            }
            else
            {
                col.Item().Extend().AlignBottom().Element(sig => DrawSignatures(sig, model));
            }
        });
        page.Footer().Element(ComposeFooter);
    }

    private void ComposeHeader(IContainer container, ContractAgreementPdfModel model)
    {
        var subtitle = model.IncludeRestArea && model.IncludeExits
            ? "Rest Area & Hotel Brochure Distribution"
            : model.IncludeRestArea
                ? "Rest Area Brochure Distribution"
                : "Hotel Brochure Distribution";

        container.Row(row =>
        {
            row.RelativeItem().AlignLeft().Column(left =>
            {
                left.Spacing(4);
                left.Item().MaxHeight(64).Element(logo =>
                {
                    if (File.Exists(_logoPath))
                        logo.Image(_logoPath).FitArea();
                    else
                        logo.Text("AD-RACK").FontSize(22).Bold().FontColor(Accent);
                });
                left.Item().Text(CompanyText(_options.InvoiceCompanyWebsite, WaveOptions.DefaultCompanyWebsite))
                    .FontSize(9);
            });

            row.RelativeItem().AlignRight().Column(col =>
            {
                col.Spacing(2);
                col.Item().Text(model.DocumentTitle).FontFamily("Arial").FontSize(30).Bold().AlignRight();
                col.Item().Text(subtitle).FontSize(8.5f).FontColor(Muted).AlignRight();
                if (model.IsProposal)
                    col.Item().Text("Not a signed contract").FontSize(8.5f).FontColor(Muted).AlignRight();
                col.Item().PaddingTop(6).Column(addr =>
                {
                    addr.Spacing(1);
                    addr.Item().Text(CompanyText(_options.InvoiceCompanyName, WaveOptions.DefaultCompanyName))
                        .FontSize(9).Bold().AlignRight();
                    foreach (var line in CompanyAddressLines())
                        addr.Item().Text(line).FontSize(9).AlignRight();
                    addr.Item().Text(CompanyText(_options.InvoiceCompanyPhone, WaveOptions.DefaultCompanyPhone))
                        .FontSize(9).AlignRight();
                });
            });
        });
    }

    private void ComposeFooter(IContainer container)
    {
        container.Column(block =>
        {
            block.Item().LineHorizontal(1).LineColor(Rule);
            block.Item().PaddingTop(6).Text("Important shipping information")
                .FontSize(9).Bold().FontColor(Colors.Black);
            block.Item().PaddingTop(6).Row(row =>
            {
                row.RelativeItem().PaddingRight(10).Column(ship =>
                {
                    ship.Spacing(1);
                    ship.Item().Text("Ship to").FontSize(9).Bold();
                    ship.Item().PaddingTop(4).Text(WaveOptions.DefaultShipToName).FontSize(8).Bold();
                    ship.Item().Text(WaveOptions.DefaultShipToAddress).FontSize(8);
                    ship.Item().Text(WaveOptions.DefaultShipToCityStateZip).FontSize(8);
                });
                row.RelativeItem().BorderLeft(1).BorderColor(Rule).PaddingHorizontal(10).Column(freight =>
                {
                    freight.Spacing(2);
                    freight.Item().Text("Freight bill").FontSize(9).Bold();
                    freight.Item().Text("Pre-pay, including ground-level inside delivery and a lift gate if needed. Mark the freight bill “Inside ground level delivery required”.")
                        .FontSize(8);
                    freight.Item().Text("Maximum 3 pallets at a time. Replenish upon request by Ad-Rack.")
                        .FontSize(8);
                });
                row.RelativeItem().BorderLeft(1).BorderColor(Rule).PaddingLeft(10).Column(office =>
                {
                    office.Spacing(2);
                    office.Item().Text("Office").FontSize(9).Bold();
                    office.Item().Text(CompanyText(_options.InvoiceCompanyName, WaveOptions.DefaultCompanyName))
                        .FontSize(8).Bold();
                    foreach (var line in CompanyAddressLines())
                        office.Item().Text(line).FontSize(8);
                });
            });
        });
    }

    private static void DrawPreamble(IContainer container, ContractAgreementPdfModel model)
    {
        var spaceNoun = model.IncludeRestArea && model.IncludeExits
            ? "rest area or display rack"
            : model.IncludeRestArea
                ? "rest area"
                : "display rack";
        container.Column(col =>
        {
            col.Spacing(10);
            col.Item().Text(text =>
            {
                text.Span("For the sum of ");
                Blank(text, Money(model.MonthlyTotal), 16);
                text.Span($" per month, {model.PaidPhrase}, Ad-Rack agrees to rent ");
                Blank(text, model.AdvertisingSpaces.ToString(Us), 6);
                text.Span($" advertising space(s) per {spaceNoun} to ");
                Blank(text, model.CustomerName, 28);
                text.Span(".");
            });
            col.Item().Text(text =>
            {
                text.Span("Ad-Rack agrees to stock this space with brochures provided by ");
                Blank(text, model.CustomerName, 40);
                text.Span(".");
            });
            col.Item().Text(text =>
            {
                text.Span($"The period of this {model.DocumentNoun} is beginning ");
                Blank(text, model.BeginningLabel, 22);
                if (!string.IsNullOrWhiteSpace(model.EndingLabel))
                {
                    text.Span(" and ending ");
                    Blank(text, model.EndingLabel, 22);
                }
                text.Span($" {model.BilledPhrase}.");
            });
            if (model.UseEmbeddedTerms)
            {
                var terms = model.IsProposal ? WithoutUnsignedProposalNotice(model.TermsText) : model.TermsText;
                col.Item().Text(TermsOnNextPage(terms));
            }
            else if (!model.IsProposal)
            {
                col.Item().Hyperlink(WaveOptions.DefaultTermsUrl).Text(text =>
                {
                    text.Span(model.TermsText + " ");
                    text.Span(DisplayTermsUrl(WaveOptions.DefaultTermsUrl)).FontColor(LinkBlue);
                });
            }
        });
    }

    private static string WithoutUnsignedProposalNotice(string terms)
    {
        const string prefix = "This proposal is not a signed contract. ";
        return terms.StartsWith(prefix, StringComparison.Ordinal) ? terms[prefix.Length..] : terms;
    }

    private static string TermsOnNextPage(string terms)
    {
        const string phrase = "Terms and Conditions.";
        if (terms.EndsWith(phrase, StringComparison.Ordinal))
            return string.Concat(terms.AsSpan(0, terms.Length - phrase.Length), "Terms and Conditions on the next page.");
        return terms.TrimEnd() + " Terms and Conditions on the next page.";
    }

    private static void DrawRoutes(IContainer container, ContractAgreementPdfModel model)
    {
        var showRest = model.IncludeRestArea;
        var showExits = model.IncludeExits || !showRest;
        if (showRest && model.IncludeExits)
        {
            DrawCombinedRoutes(container, model);
            return;
        }

        if (showRest)
            DrawRestAreaRoutes(container, model.RestAreaLines);
        else if (showExits)
            DrawExitRoutes(container, model.ExitLines);
    }

    private static void DrawCombinedRoutes(IContainer container, ContractAgreementPdfModel model)
    {
        var lines = model.RestAreaLines.Where(line => line.Selected)
            .Concat(model.ExitLines.Where(line => line.Selected));
        container.Table(table =>
        {
            table.ColumnsDefinition(columns =>
            {
                columns.RelativeColumn();
                columns.ConstantColumn(88);
                columns.ConstantColumn(78);
                columns.ConstantColumn(80);
            });
            table.Header(header =>
            {
                HeaderCell(header, "Items");
                HeaderCell(header, "Type");
                HeaderCell(header, "Locations", alignCenter: true);
                HeaderCell(header, "Monthly", alignRight: true);
            });
            foreach (var line in lines)
            {
                var restArea = line.Product == RouteProduct.RestArea;
                ItemNameCell(table, line.Title.Replace("\n", " ", StringComparison.Ordinal));
                ItemValueCell(table, restArea ? "Rest area" : "Exits");
                ItemValueCell(table, restArea ? line.LocationCount.ToString(Us) : "—", alignCenter: true);
                ItemValueCell(table, line.MonthlyAmount.ToString("C", Us), alignRight: true);
            }
        });
    }

    private static void DrawRestAreaRoutes(IContainer container, IReadOnlyList<ContractAgreementRouteLine> lines)
    {
        container.Table(table =>
        {
            table.ColumnsDefinition(columns =>
            {
                columns.RelativeColumn();
                columns.ConstantColumn(90);
                columns.ConstantColumn(90);
            });
            table.Header(header =>
            {
                HeaderCell(header, "Items");
                HeaderCell(header, "Rest Areas", alignCenter: true);
                HeaderCell(header, "Monthly", alignRight: true);
            });
            foreach (var line in lines.Where(l => l.Selected))
            {
                ItemNameCell(table, line.Title);
                ItemValueCell(table, line.LocationCount.ToString(Us), alignCenter: true);
                ItemValueCell(table, line.MonthlyAmount.ToString("C", Us), alignRight: true);
            }
        });
    }

    private static void DrawExitRoutes(IContainer container, IReadOnlyList<ContractAgreementRouteLine> lines)
    {
        container.Table(table =>
        {
            table.ColumnsDefinition(columns =>
            {
                columns.RelativeColumn();
                columns.ConstantColumn(90);
            });
            table.Header(header =>
            {
                HeaderCell(header, "Items");
                HeaderCell(header, "Monthly", alignRight: true);
            });
            foreach (var line in lines.Where(l => l.Selected))
            {
                ItemNameCell(table, line.Title.Replace("\n", " ", StringComparison.Ordinal));
                ItemValueCell(table, line.MonthlyAmount.ToString("C", Us), alignRight: true);
            }
        });
    }

    private static void HeaderCell(TableCellDescriptor header, string label, bool alignCenter = false, bool alignRight = false)
    {
        var cell = header.Cell().Background(Accent).PaddingVertical(7).PaddingHorizontal(8)
            .Text(label).FontColor(Colors.White).Bold();
        if (alignCenter) cell.AlignCenter();
        if (alignRight) cell.AlignRight();
    }

    private static void ItemNameCell(TableDescriptor table, string title)
    {
        table.Cell().BorderBottom(1).BorderColor(Rule).PaddingVertical(5).PaddingHorizontal(8)
            .Text(title).Bold();
    }

    private static void ItemValueCell(TableDescriptor table, string value, bool alignCenter = false, bool alignRight = false)
    {
        var text = table.Cell().BorderBottom(1).BorderColor(Rule).PaddingVertical(5).PaddingHorizontal(8)
            .Text(value);
        if (alignCenter) text.AlignCenter();
        if (alignRight) text.AlignRight();
    }

    private static void DrawEmbeddedContract(IContainer container, string text)
    {
        var lines = ContractTermsSource.WithCurrentShippingAddress(text)
            .Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        container.Column(col =>
        {
            col.Spacing(2);
            col.Item().PaddingBottom(8).LineHorizontal(1).LineColor(Rule);
            foreach (var line in lines)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    col.Item().PaddingTop(6);
                    continue;
                }

                col.Item().Text(line.Trim()).FontSize(11);
            }
        });
    }

    private static void DrawSignatures(IContainer container, ContractAgreementPdfModel model)
    {
        container.PaddingBottom(16).Row(row =>
        {
            row.RelativeItem().PaddingRight(16).Text(
                    $"It is the responsibility of the lessee to supply a sufficient number of brochures to stock the display racks for the duration of this {model.DocumentNoun}.")
                .FontSize(9).FontColor(Colors.Black);
            row.RelativeItem().Column(col =>
            {
                col.Item().LineHorizontal(1).LineColor(Colors.Black);
                col.Item().AlignCenter().PaddingTop(2).Text("Lessee signature / date").FontSize(8).FontColor(Colors.Black);
                col.Item().PaddingTop(14).LineHorizontal(1).LineColor(Colors.Black);
                col.Item().AlignCenter().PaddingTop(2).Text("Lessee printed name").FontSize(8).FontColor(Colors.Black);
                col.Item().PaddingTop(14).LineHorizontal(1).LineColor(Colors.Black);
                col.Item().AlignCenter().PaddingTop(2).Text("Ad-Rack / date").FontSize(8).FontColor(Colors.Black);
            });
        });
    }

    private static void Blank(TextDescriptor text, string? value, int minChars)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            text.Span(new string('_', Math.Max(minChars, 4)));
            return;
        }

        text.Span($" {value.Trim()} ").Underline().SemiBold();
    }

    private static string? Money(decimal amount, bool includeSymbol = true)
    {
        if (amount <= 0)
            return null;
        var format = includeSymbol
            ? (amount == decimal.Truncate(amount) ? "C0" : "C")
            : (amount == decimal.Truncate(amount) ? "N0" : "N2");
        return amount.ToString(format, Us);
    }

    private IEnumerable<string> CompanyAddressLines()
    {
        yield return CompanyText(_options.InvoiceCompanyAddress1, WaveOptions.DefaultCompanyAddress1);
        var suite = CompanyText(_options.InvoiceCompanyAddress2, WaveOptions.DefaultCompanyAddress2);
        if (!string.IsNullOrWhiteSpace(suite))
            yield return suite;
        yield return CompanyText(_options.InvoiceCompanyCityStateZip, WaveOptions.DefaultCompanyCityStateZip);
    }

    private static string CompanyText(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

    private static string DisplayTermsUrl(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return (uri.Scheme + "://" + uri.Host + uri.AbsolutePath).TrimEnd('/');
        return url.TrimEnd('/');
    }

    private static string Sanitize(string value)
    {
        var chars = value.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '-' : ch).ToArray();
        return new string(chars).Trim();
    }

    private static List<ContractAgreementRouteLine> BuildRouteLines(CustomerContract contract)
    {
        var templates = RestAreaTemplates.Concat(ExitTemplates).ToList();
        var selected = contract.ContractRoutes
            .Select(cr => new
            {
                Route = cr.Route,
                Product = RouteProductHelper.FromRouteName(cr.Route?.RouteName),
                Monthly = AnnualBillingHelper.BillingPeriodAmountToMonthlyRate(
                    AnnualBillingHelper.GetBillingAmount(cr), contract),
                LocationCount = CountLocations(contract, cr)
            })
            .Where(item => item.Route != null)
            .ToList();

        foreach (var item in selected)
        {
            var match = templates.FirstOrDefault(line =>
                line.Product == item.Product && line.Matches(item.Route!.RouteName));
            if (match == null)
            {
                templates.Add(new ContractAgreementRouteLine
                {
                    Product = item.Product,
                    Title = (item.Route!.RouteName ?? "").ToUpperInvariant(),
                    Match = _ => false,
                    Selected = true,
                    MonthlyAmount = item.Monthly,
                    LocationCount = item.LocationCount
                });
                continue;
            }

            match.Selected = true;
            match.MonthlyAmount += item.Monthly;
            match.LocationCount += item.LocationCount;
        }

        return templates;
    }

    private static int CountLocations(CustomerContract contract, CustomerContractRoute contractRoute)
    {
        var routeStops = contractRoute.Route?.Stops?
            .Where(s => s.Status == StopStatus.Active)
            .ToList() ?? new List<Stop>();
        var assignment = contract.Customer?.CustomerRoutes?
            .FirstOrDefault(cr => cr.RouteId == contractRoute.RouteId);
        if (assignment == null || assignment.AllStops)
            return routeStops.Count;
        var selected = assignment.CustomerRouteStops.Select(s => s.StopId).ToHashSet();
        var count = routeStops.Count(s => selected.Contains(s.Id));
        return count > 0 ? count : routeStops.Count;
    }

    private static List<ContractAgreementRouteLine> RestAreaTemplates => new()
    {
        Line(RouteProduct.RestArea, "I-64(EAST OF LEXINGTON): #1,#5,#7,#8,#9", name =>
            ContainsAll(name, "I-64", "East")),
        Line(RouteProduct.RestArea, "I-64(WEST OF LEXINGTON), AND I-71: #3,#4,#17,#18", name =>
            ContainsAll(name, "I-64", "West") || name.Contains("I-71", StringComparison.OrdinalIgnoreCase)),
        Line(RouteProduct.RestArea, "I-75: #22,#23,#24,#25", name =>
            name.Contains("I-75", StringComparison.OrdinalIgnoreCase)),
        Line(RouteProduct.RestArea, "I-65: #15,#16", name =>
            name.Contains("I-65", StringComparison.OrdinalIgnoreCase))
    };

    private static List<ContractAgreementRouteLine> ExitTemplates => new()
    {
        Line(RouteProduct.Exits, "NORTHEAST OHIO ROUTE-\n(CLEVELAND AREA & INTERSTATES)", name =>
            name.Contains("Northeast", StringComparison.OrdinalIgnoreCase)),
        Line(RouteProduct.Exits, "CENTRAL OHIO ROUTE-\n(COLUMBUS AREA & INTERSTATES)", name =>
            name.Contains("Central OH", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Central Ohio", StringComparison.OrdinalIgnoreCase)),
        Line(RouteProduct.Exits, "NORTHERN INTERSTATE ROUTE (OH)\n(TOLEDO/DAYTON AREA & INTERSTATES)", name =>
            name.Contains("Northern Interstate", StringComparison.OrdinalIgnoreCase)),
        Line(RouteProduct.Exits, "GREATER CINCINNATI-NO. KENTUCKY ROUTE", name =>
            name.Contains("Cincinnati", StringComparison.OrdinalIgnoreCase)),
        Line(RouteProduct.Exits, "GREATER LOUISVILLE, KY ROUTE", name =>
            name.Contains("Louisville", StringComparison.OrdinalIgnoreCase)),
        Line(RouteProduct.Exits, "LEXINGTON-FRANKFORT, KY ROUTE", name =>
            name.Contains("Lex-Frankfort", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Lexington", StringComparison.OrdinalIgnoreCase)),
        Line(RouteProduct.Exits, "SOUTHERN INTERSTATE ROUTE (KY, TN)", name =>
            name.Contains("I-75", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("I-65", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("Rest Area", StringComparison.OrdinalIgnoreCase)),
        Line(RouteProduct.Exits, "1/2 SOUTHERN RT. (KY,TN/I-75 OR I-65, I-24)", name =>
            name.Contains("I-65", StringComparison.OrdinalIgnoreCase)
            || name.Contains("I-24", StringComparison.OrdinalIgnoreCase)),
        Line(RouteProduct.Exits, "MID-TENNESSEE ROUTE (KNOXVILLE, I-40)", name =>
            name.Contains("Mid-TN", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Mid-Tennessee", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Mid TN", StringComparison.OrdinalIgnoreCase))
    };

    private static ContractAgreementRouteLine Line(RouteProduct product, string title, Func<string, bool> match) =>
        new()
        {
            Product = product,
            Title = title,
            Match = match
        };

    private static bool ContainsAll(string name, params string[] parts) =>
        parts.All(part => name.Contains(part, StringComparison.OrdinalIgnoreCase));
}

public sealed class ContractAgreementPdfModel
{
    public string CustomerName { get; init; } = string.Empty;
    public decimal MonthlyTotal { get; init; }
    public decimal AmountDue { get; init; }
    public string AmountDueLabel { get; init; } = "Amount due (USD):";
    public int AdvertisingSpaces { get; init; } = 1;
    public string? BeginningLabel { get; init; }
    public string? EndingLabel { get; init; }
    public string BilledPhrase { get; init; } = "billed quarterly";
    public string PaidPhrase { get; init; } = "paid quarterly in advance";
    public string DocumentTitle { get; init; } = "CONTRACT";
    public string DocumentNoun { get; init; } = "contract";
    public bool IsProposal { get; init; }
    public string TermsText { get; init; } = WaveOptions.DefaultContractTerms;
    public bool EmbedContract { get; init; }
    public string? EmbeddedContract { get; init; }
    public bool UseEmbeddedTerms => EmbedContract && !string.IsNullOrWhiteSpace(EmbeddedContract);
    public IReadOnlyList<ContractAgreementRouteLine> RestAreaLines { get; init; } =
        Array.Empty<ContractAgreementRouteLine>();
    public IReadOnlyList<ContractAgreementRouteLine> ExitLines { get; init; } =
        Array.Empty<ContractAgreementRouteLine>();
    public string? ServiceMonthNote { get; init; }
    public bool IncludeRestArea => RestAreaLines.Any(l => l.Selected);
    public bool IncludeExits => ExitLines.Any(l => l.Selected);
}

public sealed class ContractAgreementRouteLine
{
    public RouteProduct Product { get; init; }
    public string Title { get; init; } = string.Empty;
    public Func<string, bool> Match { get; init; } = _ => false;
    public bool Selected { get; set; }
    public decimal MonthlyAmount { get; set; }
    public int LocationCount { get; set; }
    public bool Matches(string? routeName) =>
        !string.IsNullOrWhiteSpace(routeName) && Match(routeName);
}
