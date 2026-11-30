using System.Globalization;
using System.Text;
using AdRackHub.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Route = AdRackHub.Models.Route;

namespace AdRackHub.Data;

public static class ChangeLogRecorder
{
    public static List<PendingChange> Collect(ApplicationDbContext context)
    {
        var pending = new List<PendingChange>();
        foreach (var entry in context.ChangeTracker.Entries().ToList())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted))
                continue;
            if (!TryClassify(entry, out var changeType))
                continue;

            var fields = ReadFields(entry);
            if (entry.State == EntityState.Modified && fields.Count == 0)
                continue;

            pending.Add(Describe(context, entry, changeType, fields));
            if (changeType == ChangeTypes.Contract && fields.Any(field => field.Name == nameof(CustomerContract.DriversNotes)))
            {
                var note = fields.Single(field => field.Name == nameof(CustomerContract.DriversNotes));
                pending.Add(Describe(context, entry, ChangeTypes.DriverNote, new List<FieldChange> { note }));
                fields.Remove(note);
                if (fields.Count == 0)
                    pending.RemoveAll(item => item.Entry == entry && item.ChangeType == ChangeTypes.Contract);
            }
        }

        SuppressReplacedLinks(pending);
        return pending;
    }

    public static List<ChangeLog> ToRows(IReadOnlyList<PendingChange> pending, string? changedBy, DateTime changedAt)
    {
        var actor = string.IsNullOrWhiteSpace(changedBy) ? null : changedBy.Trim();
        if (actor is { Length: > 100 })
            actor = actor[..100];

        var rows = new List<ChangeLog>();
        foreach (var change in pending)
        {
            var recordId = string.IsNullOrEmpty(change.RecordId) ? ReadKey(change.Entry) : change.RecordId;
            var customerId = change.CustomerId;
            var routeId = change.RouteId;
            var contractId = change.ContractId;
            var stopId = change.StopId;
            var customerRouteId = change.CustomerRouteId;
            switch (change.Entry.Entity)
            {
                case Customer customer when customer.Id > 0:
                    customerId = customer.Id;
                    break;
                case Route route when route.Id > 0:
                    routeId = route.Id;
                    break;
                case Stop stop when stop.Id > 0:
                    stopId = stop.Id;
                    routeId ??= stop.RouteId > 0 ? stop.RouteId : routeId;
                    break;
                case CustomerRoute assignment when assignment.Id > 0:
                    customerRouteId = assignment.Id;
                    customerId = assignment.CustomerId;
                    routeId = assignment.RouteId;
                    break;
                case CustomerContract contract when contract.Id > 0:
                    contractId = contract.Id;
                    customerId = contract.CustomerId;
                    break;
            }

            rows.Add(new ChangeLog
            {
                ChangedAt = changedAt,
                ChangeType = change.ChangeType,
                Action = change.Action,
                EntityName = change.EntityName,
                RecordId = Trim(recordId, 40),
                CustomerId = customerId,
                RouteId = routeId,
                ContractId = contractId,
                StopId = stopId,
                CustomerRouteId = customerRouteId,
                Summary = Trim(change.Summary, 500) ?? change.ChangeType,
                Detail = Trim(BuildDetail(change), 2000),
                ChangedBy = actor
            });
        }

        return rows;
    }

    private static PendingChange Describe(
        ApplicationDbContext context,
        EntityEntry entry,
        string changeType,
        List<FieldChange> fields)
    {
        var action = entry.State switch
        {
            EntityState.Added => ChangeActions.Insert,
            EntityState.Deleted => ChangeActions.Delete,
            _ => ChangeActions.Update
        };
        var customerRouteId = ReadInt(entry, nameof(CustomerRouteStop.CustomerRouteId));
        var customerId = ReadInt(entry, nameof(Customer.Id)) is int ownCustomer && entry.Entity is Customer
            ? ownCustomer
            : ReadInt(entry, "CustomerId");
        var routeId = entry.Entity is Route
            ? ReadInt(entry, nameof(Route.Id))
            : ReadInt(entry, nameof(Stop.RouteId));
        if (entry.Entity is CustomerRoute customerRoute)
        {
            customerId = customerRoute.CustomerId;
            routeId = customerRoute.RouteId;
            customerRouteId = customerRoute.Id > 0 ? customerRoute.Id : null;
        }

        if (entry.Entity is CustomerRouteStop)
        {
            var parent = context.CustomerRoutes.Local.FirstOrDefault(route => route.Id == customerRouteId);
            if (parent != null)
            {
                customerId = parent.CustomerId;
                routeId = parent.RouteId;
            }
        }

        var contractId = entry.Entity is CustomerContract
            ? ReadInt(entry, nameof(CustomerContract.Id))
            : ReadInt(entry, nameof(CustomerContractRoute.CustomerContractId));
        var stopId = entry.Entity is Stop
            ? ReadInt(entry, nameof(Stop.Id))
            : ReadInt(entry, nameof(CustomerRouteStop.StopId));

        return new PendingChange
        {
            Entry = entry,
            ChangeType = changeType,
            Action = action,
            EntityName = entry.Metadata.ClrType.Name,
            RecordId = entry.State == EntityState.Added ? null : ReadKey(entry),
            CustomerId = customerId,
            RouteId = routeId,
            ContractId = contractId,
            StopId = stopId,
            CustomerRouteId = customerRouteId,
            Summary = SummaryFor(entry, changeType, action),
            Fields = changeType == ChangeTypes.DriverNote
                ? fields.Where(field => field.Name == nameof(CustomerContract.DriversNotes)).ToList()
                : fields
        };
    }

    private static void SuppressReplacedLinks(List<PendingChange> pending)
    {
        Suppress(pending, ChangeTypes.StopAssignment, change => $"{change.CustomerRouteId}:{change.StopId}");
        Suppress(pending, ChangeTypes.ContractRoute, change => $"{change.ContractId}:{change.RouteId}");
    }

    private static void Suppress(List<PendingChange> pending, string changeType, Func<PendingChange, string> key)
    {
        var added = pending
            .Where(change => change.ChangeType == changeType && change.Action == ChangeActions.Insert)
            .Select(key)
            .ToHashSet(StringComparer.Ordinal);
        var removed = pending
            .Where(change => change.ChangeType == changeType && change.Action == ChangeActions.Delete)
            .Select(key)
            .ToHashSet(StringComparer.Ordinal);
        added.IntersectWith(removed);
        if (added.Count == 0)
            return;
        pending.RemoveAll(change => change.ChangeType == changeType && added.Contains(key(change)));
    }

    private static bool TryClassify(EntityEntry entry, out string changeType)
    {
        changeType = entry.Entity switch
        {
            Route => ChangeTypes.Route,
            Stop => ChangeTypes.Stop,
            CustomerRoute => ChangeTypes.CustomerRoute,
            CustomerRouteStop => ChangeTypes.StopAssignment,
            CustomerContract => ChangeTypes.Contract,
            CustomerContractRoute => ChangeTypes.ContractRoute,
            CustomerBrochureInventory => ChangeTypes.Inventory,
            CustomerNote note when note.Kind == CustomerNoteKind.BrochuresNeeded => ChangeTypes.BrochuresNeeded,
            CustomerNote => ChangeTypes.Activity,
            Customer => ChangeTypes.Customer,
            Contact => ChangeTypes.Contact,
            _ => string.Empty
        };
        return changeType.Length > 0;
    }

    private static List<FieldChange> ReadFields(EntityEntry entry)
    {
        PropertyValues? stored = null;
        if (entry.State == EntityState.Modified)
        {
            try
            {
                stored = entry.GetDatabaseValues();
            }
            catch (InvalidOperationException)
            {
                stored = null;
            }
        }

        var fields = new List<FieldChange>();
        foreach (var property in entry.Properties)
        {
            if (property.Metadata.IsPrimaryKey() || property.Metadata.IsShadowProperty())
                continue;
            var name = property.Metadata.Name;
            var current = FormatValue(property.CurrentValue);
            var original = entry.State switch
            {
                EntityState.Added => "",
                EntityState.Deleted => FormatValue(property.OriginalValue ?? property.CurrentValue),
                _ => FormatValue(stored?[name] ?? property.OriginalValue)
            };
            if (entry.State == EntityState.Modified && original == current)
                continue;
            if (entry.State == EntityState.Added && current.Length == 0)
                continue;
            if (entry.State == EntityState.Deleted && original.Length == 0)
                continue;
            if (name == nameof(CustomerContract.EmbeddedContract))
            {
                fields.Add(new FieldChange(name, original.Length == 0 ? "" : "saved text", current.Length == 0 ? "" : "saved text"));
                continue;
            }

            fields.Add(new FieldChange(name, original, current));
        }

        return fields;
    }

    private static string SummaryFor(EntityEntry entry, string changeType, string action)
    {
        var name = entry.Entity switch
        {
            Route route => route.RouteName,
            Stop stop => stop.StopName,
            Customer customer => customer.CustomerName,
            CustomerContract contract => contract.ContractName,
            CustomerNote note => note.Body,
            _ => changeType
        };
        name = name.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (name.Length > 160)
            name = name[..160];
        return string.IsNullOrEmpty(name) ? $"{action} {changeType}" : $"{action} {changeType}: {name}";
    }

    private static string? BuildDetail(PendingChange change)
    {
        if (change.ChangeType == ChangeTypes.DriverNote)
        {
            var note = change.Fields.FirstOrDefault();
            return note == null ? null : $"FROM: {note.From}\nTO: {note.To}";
        }

        if (change.Fields.Count == 0)
            return null;
        var builder = new StringBuilder();
        foreach (var field in change.Fields)
        {
            if (builder.Length > 0)
                builder.Append('\n');
            builder.Append(field.Name).Append(": ").Append(field.From).Append(" → ").Append(field.To);
        }

        return builder.ToString();
    }

    private static string? ReadKey(EntityEntry entry)
    {
        var key = entry.Properties.FirstOrDefault(property => property.Metadata.IsPrimaryKey());
        var value = key?.CurrentValue ?? key?.OriginalValue;
        return value?.ToString();
    }

    private static int? ReadInt(EntityEntry entry, string name)
    {
        var property = entry.Properties.FirstOrDefault(item => item.Metadata.Name == name);
        if (property == null)
            return null;
        var value = entry.State == EntityState.Deleted ? property.OriginalValue ?? property.CurrentValue : property.CurrentValue;
        return value is int number && number > 0 ? number : null;
    }

    private static string FormatValue(object? value)
    {
        if (value == null)
            return "";
        var text = value switch
        {
            DateOnly day => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            DateTime time => time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            bool flag => flag ? "True" : "False",
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture) ?? "",
            _ => value.ToString() ?? ""
        };
        text = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return text.Length <= 180 ? text : text[..180] + "...";
    }

    private static string? Trim(string? value, int max)
    {
        if (string.IsNullOrEmpty(value))
            return value;
        return value.Length <= max ? value : value[..max];
    }

    public sealed class PendingChange
    {
        public EntityEntry Entry { get; init; } = null!;
        public string ChangeType { get; init; } = string.Empty;
        public string Action { get; init; } = string.Empty;
        public string EntityName { get; init; } = string.Empty;
        public string? RecordId { get; set; }
        public int? CustomerId { get; init; }
        public int? RouteId { get; init; }
        public int? ContractId { get; init; }
        public int? StopId { get; init; }
        public int? CustomerRouteId { get; init; }
        public string Summary { get; init; } = string.Empty;
        public List<FieldChange> Fields { get; init; } = new();
    }

    public sealed record FieldChange(string Name, string From, string To);
}
