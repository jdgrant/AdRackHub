using System.ComponentModel;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using AdRackHub.Models;
using AdRackHub.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace AdRackHub.Services;

[McpServerToolType]
public sealed class AgentMcpTools
{
    public const string Instructions =
        "Use search_customers before create_customer. New records default to Prospect. Creating a Customer, or changing a Prospect to Customer, assigns a brochure ID and sends it to Wave. Omit unchanged fields; null or \"\" clears a field. No delete. create_activity. list_activities reads open tasks. billing_due, billing_outstanding, billing_forecast, contract_end_dates, invoice_reminder_template, route_period_report, driver_change_report, and brochure_receipt_matches are read-only. log_stop_visit saves a visit.";

    private readonly IAgentCustomerApi _api;
    private readonly IAgentActivityApi _activities;
    private readonly IAgentVisitApi _visits;
    private readonly IAgentBillingApi _billing;
    private readonly IRoutePeriodReportApi _routeReports;
    private readonly IDriverChangeReportApi _driverChanges;
    private readonly IInvoiceReminderReader _reminders;
    private readonly IHttpContextAccessor _http;
    private readonly IOptions<WaveOptions> _wave;
    private readonly ILogger<AgentMcpTools> _logger;

    public AgentMcpTools(
        IAgentCustomerApi api,
        IAgentActivityApi activities,
        IAgentVisitApi visits,
        IAgentBillingApi billing,
        IRoutePeriodReportApi routeReports,
        IDriverChangeReportApi driverChanges,
        IInvoiceReminderReader reminders,
        IHttpContextAccessor http,
        IOptions<WaveOptions> wave,
        ILogger<AgentMcpTools> logger)
    {
        _api = api;
        _activities = activities;
        _visits = visits;
        _billing = billing;
        _routeReports = routeReports;
        _driverChanges = driverChanges;
        _reminders = reminders;
        _http = http;
        _wave = wave;
        _logger = logger;
    }

    [Authorize(Policy = McpPolicies.Read)]
    [McpServerTool(Name = "search_customers", Title = "Search customers", ReadOnly = true, OpenWorld = false, Destructive = false, Idempotent = true, UseStructuredContent = true)]
    [Description("Search and filter customers and prospects, including contacts. Use this before creating a record. type Customer, Prospect, ExpandedProspect, or all. Prospect includes expanded prospects. status Active, Inactive, or all. page starts at 1. pageSize defaults to 50 and cannot exceed 100.")]
    public Task<AgentCustomerListDto> SearchCustomers(
        [Description("Customer, Prospect, ExpandedProspect, or all. Omit to return every type.")] string? type,
        [Description("Active, Inactive, or all. Omit to return every status.")] string? status,
        [Description("Matches id, business name, address, city, state, zip, phone, email, web URL, and contact name, title, email, or phone.")] string? search,
        [Description("Page number, starting at 1.")] int page = 1,
        [Description("Page size. Default 50. Maximum 100.")] int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        RequireScope(McpPolicies.ReadScope);
        return Complete(_api.ListAsync(type, status, search, page, pageSize, HubBase(), cancellationToken), "search_customers");
    }

    [Authorize(Policy = McpPolicies.Read)]
    [McpServerTool(Name = "get_customer", Title = "Get customer", ReadOnly = true, OpenWorld = false, Destructive = false, Idempotent = true, UseStructuredContent = true)]
    [Description("Get one customer or prospect by id, including every contact. Use this when the id is already known.")]
    public Task<AgentCustomerDto> GetCustomer(
        [Description("AdRackHub customer or prospect id.")] int id,
        CancellationToken cancellationToken = default)
    {
        RequireScope(McpPolicies.ReadScope);
        return Complete(_api.GetAsync(id, HubBase(), cancellationToken), "get_customer");
    }

    [Authorize(Policy = McpPolicies.Write)]
    [McpServerTool(Name = "create_customer", Title = "Create customer", ReadOnly = false, OpenWorld = false, Destructive = false, Idempotent = false, UseStructuredContent = true)]
    [Description("Create a customer or prospect and optional contacts. type defaults to Prospect when omitted. Creating a Customer assigns a brochure ID and sends the record to Wave. Use Prospect unless the business is a paying customer. If possible duplicates exist, this does not create a record; review the matches and call again with acknowledgeDuplicateIds set to every returned id. Do not send contacts on a later update.")]
    public async Task<AgentCreateToolResult> CreateCustomer(
        [Description("Customer object. customerName is required. type is Customer or Prospect and defaults to Prospect. Optional contacts is an array. Omit a field to leave the default. A contact name defaults to the business name. LinkedIn must be a linkedin.com/in or /pub profile. sendInvoice true plus an email sets invoice receipt to Both.")] JsonElement customer,
        [Description("Ids from an earlier duplicate check. Creation continues only when every current match id is listed.")] int[]? acknowledgeDuplicateIds = null,
        CancellationToken cancellationToken = default)
    {
        RequireScope(McpPolicies.WriteScope);
        if (customer.ValueKind != JsonValueKind.Object)
            throw new McpException("customer must be a JSON object.");

        var body = WithDefaultProspectType(customer);
        var hub = HubBase();
        var duplicates = await _api.FindPotentialDuplicatesAsync(
            Text(body, "customerName"),
            Text(body, "email") ?? FirstContactText(body, "email"),
            Text(body, "phone") ?? FirstContactText(body, "phone") ?? FirstContactText(body, "cellPhone"),
            hub,
            cancellationToken);
        var acknowledged = new HashSet<int>(acknowledgeDuplicateIds ?? Array.Empty<int>());
        if (duplicates.Count > 0 && duplicates.Any(match => !acknowledged.Contains(match.Id)))
        {
            return new AgentCreateToolResult
            {
                Created = false,
                Message = "Possible duplicates exist. Ask which record to use, or call create_customer again with acknowledgeDuplicateIds set to every returned id.",
                Duplicates = duplicates.ToList()
            };
        }

        var created = await Complete(_api.CreateAsync(body, hub, cancellationToken), "create_customer");
        var waveNote = string.Equals(created.Type, "Customer", StringComparison.OrdinalIgnoreCase)
            ? " A brochure ID was assigned and the customer was sent to Wave."
            : "";
        return new AgentCreateToolResult
        {
            Created = true,
            Message = "Created." + waveNote,
            Customer = created
        };
    }

    [Authorize(Policy = McpPolicies.Write)]
    [McpServerTool(Name = "update_customer", Title = "Update customer", ReadOnly = false, OpenWorld = false, Destructive = false, Idempotent = true, UseStructuredContent = true)]
    [Description("Update only the supplied customer or prospect fields. Omit a field to leave it unchanged. Send null or an empty string to clear an optional field. Do not send contacts here. Changing type from Prospect to Customer assigns a brochure ID and sends the record to Wave. This cannot assign ExpandedProspect and cannot delete.")]
    public Task<AgentCustomerDto> UpdateCustomer(
        [Description("AdRackHub customer or prospect id.")] int id,
        [Description("Object containing only the fields to change. Omit unchanged fields. Null or \"\" clears an optional string.")] JsonElement fields,
        CancellationToken cancellationToken = default)
    {
        RequireScope(McpPolicies.WriteScope);
        if (fields.ValueKind != JsonValueKind.Object)
            throw new McpException("fields must be a JSON object.");
        return Complete(_api.UpdateAsync(id, fields, HubBase(), cancellationToken), "update_customer");
    }

    [Authorize(Policy = McpPolicies.Write)]
    [McpServerTool(Name = "add_contact", Title = "Add contact", ReadOnly = false, OpenWorld = false, Destructive = false, Idempotent = false, UseStructuredContent = true)]
    [Description("Add one contact to an existing customer or prospect. name defaults to the business name. LinkedIn must be a linkedin.com/in or /pub profile. sendInvoice true plus an email sets the record's invoice receipt to Both. Returns the customer with all contacts.")]
    public Task<AgentCustomerDto> AddContact(
        [Description("AdRackHub customer or prospect id.")] int customerId,
        [Description("Contact object. Omit a field to leave its default. Null or \"\" clears an optional string on later updates.")] JsonElement contact,
        CancellationToken cancellationToken = default)
    {
        RequireScope(McpPolicies.WriteScope);
        if (contact.ValueKind != JsonValueKind.Object)
            throw new McpException("contact must be a JSON object.");
        return Complete(_api.AddContactAsync(customerId, contact, HubBase(), cancellationToken), "add_contact");
    }

    [Authorize(Policy = McpPolicies.Write)]
    [McpServerTool(Name = "update_contact", Title = "Update contact", ReadOnly = false, OpenWorld = false, Destructive = false, Idempotent = true, UseStructuredContent = true)]
    [Description("Update only the supplied fields on one contact. Omit a field to leave it unchanged. Send null or an empty string to clear an optional field. LinkedIn must be a linkedin.com/in or /pub profile. sendInvoice true plus an email sets invoice receipt to Both. Returns the customer with all contacts.")]
    public Task<AgentCustomerDto> UpdateContact(
        [Description("AdRackHub customer or prospect id.")] int customerId,
        [Description("Contact id on that record.")] int contactId,
        [Description("Object containing only the contact fields to change. Omit unchanged fields. Null or \"\" clears an optional string.")] JsonElement fields,
        CancellationToken cancellationToken = default)
    {
        RequireScope(McpPolicies.WriteScope);
        if (fields.ValueKind != JsonValueKind.Object)
            throw new McpException("fields must be a JSON object.");
        return Complete(_api.UpdateContactAsync(customerId, contactId, fields, HubBase(), cancellationToken), "update_contact");
    }

    [Authorize(Policy = McpPolicies.Read)]
    [McpServerTool(Name = "list_activities", Title = "List activities", ReadOnly = true, OpenWorld = false, Destructive = false, Idempotent = true, UseStructuredContent = true)]
    [Description("Read Hub activities for a twice-daily review. The default status is open, which is New and Working, and includes tasks and email follow-ups. kind can be Task, Email, Note, Call, Meeting, Action, BrochuresNeeded, or all. status can be open, all, New, Working, or Done.")]
    public Task<AgentActivityListDto> ListActivities(
        [Description("open, all, New, Working, or Done. Omit for open.")] string? status,
        [Description("Task, Email, Note, Call, Meeting, Action, BrochuresNeeded, or all.")] string? kind,
        [Description("Limit to one customer or prospect id.")] int? customerId,
        [Description("Matches the note, customer name, or who logged it.")] string? search,
        [Description("Page number, starting at 1.")] int page = 1,
        [Description("Page size. Default 50. Maximum 100.")] int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        RequireScope(McpPolicies.ReadScope);
        return Complete(_activities.ListAsync(status, kind, customerId, search, page, pageSize, HubBase(), cancellationToken), "list_activities");
    }

    [Authorize(Policy = McpPolicies.Write)]
    [McpServerTool(Name = "create_activity", Title = "Create activity", ReadOnly = false, OpenWorld = false, Destructive = false, Idempotent = false, UseStructuredContent = true)]
    [Description("Create any Hub activity on a customer or prospect. kind is Note, Call, Email, Meeting, Action, Task, or Brochures Needed. Omit kind only for a plain note. Use search_customers first and pass customerId. customerName works only when one record has that exact name. status defaults to New. body is required.")]
    public Task<AgentActivityDto> CreateActivity(
        [Description("Activity text. Required. 4000 characters or fewer.")] string body,
        [Description("Note, Call, Email, Meeting, Action, Task, or Brochures Needed. Omit only for a plain note.")] string? kind = null,
        [Description("AdRackHub customer or prospect id from search_customers.")] int? customerId = null,
        [Description("Business name. Used only when customerId is omitted and exactly one record matches.")] string? customerName = null,
        [Description("New, Working, or Done. Omit for New.")] string? status = null,
        [Description("Due date as yyyy-MM-dd. Tasks and Brochures Needed default to today when omitted.")] string? dueDate = null,
        CancellationToken cancellationToken = default)
    {
        RequireScope(McpPolicies.WriteScope);
        var user = _http.HttpContext?.User;
        var createdBy = user?.FindFirstValue(ClaimTypes.Email) ?? user?.Identity?.Name;
        return Complete(_activities.CreateAsync(customerId, customerName, kind, status, dueDate, body, createdBy, HubBase(), cancellationToken), "create_activity");
    }

    [Authorize(Policy = McpPolicies.Read)]
    [McpServerTool(Name = "billing_due", Title = "Bills due", ReadOnly = true, OpenWorld = false, Destructive = false, Idempotent = true, UseStructuredContent = true)]
    [Description("Read contracts due to be billed for a month, plus invoices already submitted for that month. Omit year and month for the current month. This does not send invoices or change billing.")]
    public Task<AgentBillingDueDto> BillingDue(
        [Description("Billing year. Send with month, or omit both for the current month.")] int? year,
        [Description("Billing month, 1 through 12.")] int? month,
        [Description("Matches customer, contract, or route name.")] string? search,
        [Description("Page number, starting at 1.")] int page = 1,
        [Description("Page size. Default 50. Maximum 100.")] int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        RequireScope(McpPolicies.ReadScope);
        return Complete(_billing.DueAsync(year, month, search, page, pageSize, HubBase(), cancellationToken), "billing_due");
    }

    [Authorize(Policy = McpPolicies.Read)]
    [McpServerTool(Name = "billing_outstanding", Title = "Outstanding invoices", ReadOnly = true, OpenWorld = false, Destructive = false, Idempotent = true, UseStructuredContent = true)]
    [Description("Read submitted invoices that have not been received, with totals and aging. age can be under30, 30-60, or over60. weeks is the minimum weeks late. This does not mark invoices received.")]
    public Task<AgentBillingOutstandingDto> BillingOutstanding(
        [Description("Matches customer, contract, period, invoice id, or Wave invoice number.")] string? search,
        [Description("under30, 30-60, or over60.")] string? age,
        [Description("Minimum weeks late. Omit for every outstanding invoice.")] int? weeks,
        [Description("Page number, starting at 1.")] int page = 1,
        [Description("Page size. Default 50. Maximum 100.")] int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        RequireScope(McpPolicies.ReadScope);
        return Complete(_billing.OutstandingAsync(search, age, weeks, page, pageSize, HubBase(), cancellationToken), "billing_outstanding");
    }

    [Authorize(Policy = McpPolicies.Read)]
    [McpServerTool(Name = "billing_forecast", Title = "Billing forecast", ReadOnly = true, OpenWorld = false, Destructive = false, Idempotent = true, UseStructuredContent = true)]
    [Description("Read the billing forecast. Months lists each upcoming month total. Lines are the contracts in the selected month. months defaults to 12 and cannot exceed 24. ignoreEndDate includes contracts past their end date. This does not create invoices.")]
    public Task<AgentBillingForecastDto> BillingForecast(
        [Description("Selected year. Send with month, or omit both for the current month.")] int? year,
        [Description("Selected month, 1 through 12.")] int? month,
        [Description("How many months to forecast, from 1 to 24. Default 12.")] int? months,
        [Description("When true, contracts past their end date stay in the forecast.")] bool ignoreEndDate = false,
        [Description("Page number for the selected month's lines, starting at 1.")] int page = 1,
        [Description("Page size. Default 50. Maximum 100.")] int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        RequireScope(McpPolicies.ReadScope);
        return Complete(_billing.ForecastAsync(year, month, months, ignoreEndDate, page, pageSize, HubBase(), cancellationToken), "billing_forecast");
    }

    [Authorize(Policy = McpPolicies.Read)]
    [McpServerTool(Name = "contract_end_dates", Title = "Contract end dates", ReadOnly = true, OpenWorld = false, Destructive = false, Idempotent = true, UseStructuredContent = true)]
    [Description("Read contracts that have an end date, earliest first. activeMonths is the service months as a start-end range, such as 4-9 or 1-12. when can be all, ending, expired, or later. ending is the next 30 days, including today. This does not change contracts.")]
    public Task<AgentContractEndDatesDto> ContractEndDates(
        [Description("Matches customer or contract name.")] string? search,
        [Description("all, ending, expired, or later. Omit for all.")] string? when,
        [Description("Page number, starting at 1.")] int page = 1,
        [Description("Page size. Default 50. Maximum 100.")] int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        RequireScope(McpPolicies.ReadScope);
        return Complete(_billing.ContractEndsAsync(search, when, page, pageSize, HubBase(), cancellationToken), "contract_end_dates");
    }

    [Authorize(Policy = McpPolicies.Read)]
    [McpServerTool(Name = "invoice_reminder_template", Title = "Invoice reminder template", ReadOnly = true, OpenWorld = false, Destructive = false, Idempotent = true, UseStructuredContent = true)]
    [Description("Read the Admin invoice reminder template and render it with sample data, or for one invoice when invoiceId is set. This does not change the saved template and does not send email.")]
    public Task<AgentInvoiceReminderReadDto> InvoiceReminderTemplate(
        [Description("Invoice id to render. Omit for the saved template plus a sample rendering.")] int? invoiceId = null,
        CancellationToken cancellationToken = default)
    {
        RequireScope(McpPolicies.ReadScope);
        return Complete(_reminders.ReadAsync(invoiceId, false, HubBase(), cancellationToken), "invoice_reminder_template");
    }

    [Authorize(Policy = McpPolicies.Read)]
    [McpServerTool(Name = "search_stops", Title = "Search stops", ReadOnly = true, OpenWorld = false, Destructive = false, Idempotent = true, UseStructuredContent = true)]
    [Description("Find a route stop before logging a visit. Search matches the stop name, route name, city, or highway exit. Use the returned id as stopId on log_stop_visit.")]
    public Task<AgentStopListDto> SearchStops(
        [Description("Stop name, route name, city, or highway exit.")] string? search,
        [Description("Limit to one route id.")] int? routeId,
        [Description("Page number, starting at 1.")] int page = 1,
        [Description("Page size. Default 50. Maximum 100.")] int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        RequireScope(McpPolicies.ReadScope);
        return Complete(_visits.SearchStopsAsync(search, routeId, page, pageSize, HubBase(), cancellationToken), "search_stops");
    }

    [Authorize(Policy = McpPolicies.Read)]
    [McpServerTool(Name = "list_visits", Title = "List visits", ReadOnly = true, OpenWorld = false, Destructive = false, Idempotent = true, UseStructuredContent = true)]
    [Description("List logged stop visits, including the date, driver, inspection summary, and before and after photo links.")]
    public Task<AgentVisitListDto> ListVisits(
        [Description("Limit to one stop id.")] int? stopId,
        [Description("Limit to one route id.")] int? routeId,
        [Description("Page number, starting at 1.")] int page = 1,
        [Description("Page size. Default 50. Maximum 100.")] int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        RequireScope(McpPolicies.ReadScope);
        return Complete(_visits.ListVisitsAsync(stopId, routeId, page, pageSize, HubBase(), cancellationToken), "list_visits");
    }

    [Authorize(Policy = McpPolicies.Write)]
    [McpServerTool(Name = "log_stop_visit", Title = "Log stop visit", ReadOnly = false, OpenWorld = false, Destructive = false, Idempotent = false, UseStructuredContent = true)]
    [Description("Log one stop visit with the date, driver, before and after photos, and an inspection summary of what was replaced. Pass images as base64 or data URLs in beforeImageBase64 and afterImageBase64. JPG, PNG, GIF, or WEBP, 8 MB or smaller each. Send stopId from search_stops, or stopName plus routeName when that pair matches one stop.")]
    public Task<AgentVisitDto> LogStopVisit(
        [Description("Driver who made the visit.")] string driverName,
        [Description("Before photo from the email, as base64 or a data URL.")] string beforeImageBase64,
        [Description("After photo from the email, as base64 or a data URL.")] string afterImageBase64,
        [Description("Stop id from search_stops. Preferred when the email does not name a unique stop.")] int? stopId = null,
        [Description("Route name used with stopName when stopId is unknown.")] string? routeName = null,
        [Description("Stop name used when stopId is unknown.")] string? stopName = null,
        [Description("Original before file name, such as before.jpg.")] string? beforeFileName = null,
        [Description("Original after file name, such as after.jpg.")] string? afterFileName = null,
        [Description("Optional. Image type is detected from the bytes.")] string? beforeContentType = null,
        [Description("Optional. Image type is detected from the bytes.")] string? afterContentType = null,
        [Description("When the visit happened, as an ISO-8601 date and time. Omit to use the current time.")] string? visitedAt = null,
        [Description("Required inspection summary of what was replaced. 1000 characters or fewer.")] string? notes = null,
        CancellationToken cancellationToken = default)
    {
        RequireScope(McpPolicies.WriteScope);
        var user = _http.HttpContext?.User;
        return Complete(_visits.LogAsync(new AgentVisitUpload
        {
            StopId = stopId,
            RouteName = routeName,
            StopName = stopName,
            DriverName = driverName,
            VisitedAt = visitedAt,
            Notes = notes,
            BeforeImageBase64 = beforeImageBase64,
            BeforeFileName = beforeFileName,
            BeforeContentType = beforeContentType,
            AfterImageBase64 = afterImageBase64,
            AfterFileName = afterFileName,
            AfterContentType = afterContentType
        }, HubBase(), user?.FindFirstValue(ClaimTypes.NameIdentifier), user?.FindFirstValue(ClaimTypes.Email) ?? user?.Identity?.Name, cancellationToken), "log_stop_visit");
    }

    [Authorize(Policy = McpPolicies.Read)]
    [McpServerTool(Name = "route_period_report", Title = "Route period report", ReadOnly = true, OpenWorld = false, Destructive = false, Idempotent = true, UseStructuredContent = true)]
    [Description("Read Hub data for a route report. weeks defaults to 4. ending is yyyy-MM-dd and defaults to today. product is Exits, RestArea, or all. routeId limits the report to one route. Returns inventory receipts, open Brochures Needed requests, dated contract fields, imported contract history, current contract driver notes, and logged stop changes. Does not change records. Use driver_change_report for the driver handout.")]
    public Task<RoutePeriodReportDto> RoutePeriodReport(
        [Description("Last day of the window, yyyy-MM-dd. Omit for today.")] string? ending = null,
        [Description("Number of weeks ending on that day, from 1 to 52. Omit for 4.")] int? weeks = null,
        [Description("Exits, RestArea, or all. Omit for all.")] string? product = null,
        [Description("Limit to one route id.")] int? routeId = null,
        CancellationToken cancellationToken = default)
    {
        RequireScope(McpPolicies.ReadScope);
        return Complete(_routeReports.BuildAsync(ending, weeks, product, routeId, HubBase(), cancellationToken), "route_period_report");
    }

    [Authorize(Policy = McpPolicies.Read)]
    [McpServerTool(Name = "driver_change_report", Title = "Driver change report", ReadOnly = true, OpenWorld = false, Destructive = false, Idempotent = true, UseStructuredContent = true)]
    [Description("Read the change list to give drivers. weeks defaults to 4. ending is yyyy-MM-dd and defaults to today. product defaults to Exits. RestArea omits stop additions and removals. routeId limits the list to one route. Returns one section per route with dated lines. Does not change records. Older edits were not recorded.")]
    public Task<DriverChangeReport> DriverChangeReport(
        [Description("Last day of the window, yyyy-MM-dd. Omit for today.")] string? ending = null,
        [Description("Number of weeks ending on that day, from 1 to 52. Omit for 4.")] int? weeks = null,
        [Description("Exits, RestArea, or all. Omit for Exits.")] string? product = null,
        [Description("Limit to one route id.")] int? routeId = null,
        CancellationToken cancellationToken = default)
    {
        RequireScope(McpPolicies.ReadScope);
        return Complete(_driverChanges.BuildForAgentAsync(ending, weeks, product, routeId, cancellationToken), "driver_change_report");
    }

    [Authorize(Policy = McpPolicies.Read)]
    [McpServerTool(Name = "brochure_receipt_matches", Title = "Brochure receipt matches", ReadOnly = true, OpenWorld = false, Destructive = false, Idempotent = true, UseStructuredContent = true)]
    [Description("Read-only preview of open Brochures Needed requests that were opened on or before a later positive receipt. Nothing is marked done. Use this to review history before any cleanup.")]
    public Task<BrochureReceiptMatchPreviewDto> BrochureReceiptMatches(CancellationToken cancellationToken = default)
    {
        RequireScope(McpPolicies.ReadScope);
        return Complete(_routeReports.PreviewMatchesAsync(HubBase(), cancellationToken), "brochure_receipt_matches");
    }

    private async Task<T> Complete<T>(Task<AgentCallResult<T>> call, string tool)
    {
        try
        {
            var result = await call;
            if (result.Error != null)
                throw new McpException(Format(result.Error));
            return result.Body!;
        }
        catch (McpException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "MCP tool {Tool} failed.", tool);
            throw new McpException("The request could not be completed.");
        }
    }

    private void RequireScope(string scope)
    {
        var user = _http.HttpContext?.User;
        if (user?.Identity?.IsAuthenticated != true || !user.HasClaim(McpPolicies.ScopeClaim, scope))
            throw new McpException("Sign in with an AdRackHub admin account is required.");
    }

    private string HubBase()
    {
        var request = _http.HttpContext?.Request ?? throw new McpException("Sign in with an AdRackHub admin account is required.");
        return McpPublicUrl.Base(request, _wave.Value.PublicBaseUrl);
    }

    private static JsonElement WithDefaultProspectType(JsonElement body)
    {
        if (AgentJson.Has(body, "type"))
            return body;
        var node = JsonNode.Parse(body.GetRawText()) as JsonObject ?? new JsonObject();
        node["type"] = "Prospect";
        return JsonSerializer.Deserialize<JsonElement>(node.ToJsonString());
    }

    private static string? Text(JsonElement body, string name)
    {
        if (!AgentJson.Try(body, name, out var value) || value.ValueKind != JsonValueKind.String)
            return null;
        return value.GetString();
    }

    private static string? FirstContactText(JsonElement body, string name)
    {
        if (!AgentJson.Try(body, "contacts", out var contacts) || contacts.ValueKind != JsonValueKind.Array)
            return null;
        foreach (var item in contacts.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object && AgentJson.Try(item, name, out var value) && value.ValueKind == JsonValueKind.String)
                return value.GetString();
        }
        return null;
    }

    private static string Format(AgentErrorDto error)
    {
        if (error.Errors is { Count: > 0 })
            return string.Join(" ", error.Errors);
        return string.IsNullOrWhiteSpace(error.Error) ? "The request is invalid." : error.Error;
    }
}
