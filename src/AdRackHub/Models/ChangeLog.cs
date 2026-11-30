using System.ComponentModel.DataAnnotations;

namespace AdRackHub.Models;

public static class ChangeTypes
{
    public const string Route = "Route";
    public const string Stop = "Stop";
    public const string Contract = "Contract";
    public const string ContractRoute = "ContractRoute";
    public const string DriverNote = "DriverNote";
    public const string CustomerRoute = "CustomerRoute";
    public const string StopAssignment = "StopAssignment";
    public const string Inventory = "Inventory";
    public const string BrochuresNeeded = "BrochuresNeeded";
    public const string Activity = "Activity";
    public const string Customer = "Customer";
    public const string Contact = "Contact";
}

public static class ChangeActions
{
    public const string Insert = "Insert";
    public const string Update = "Update";
    public const string Delete = "Delete";
}

public class ChangeLog
{
    public int Id { get; set; }

    public DateTime ChangedAt { get; set; } = DateTime.UtcNow;

    [Required]
    [StringLength(40)]
    public string ChangeType { get; set; } = string.Empty;

    [Required]
    [StringLength(20)]
    public string Action { get; set; } = string.Empty;

    [Required]
    [StringLength(80)]
    public string EntityName { get; set; } = string.Empty;

    [StringLength(40)]
    public string? RecordId { get; set; }

    public int? CustomerId { get; set; }

    public int? RouteId { get; set; }

    public int? ContractId { get; set; }

    public int? StopId { get; set; }

    public int? CustomerRouteId { get; set; }

    [StringLength(500)]
    public string Summary { get; set; } = string.Empty;

    [StringLength(2000)]
    public string? Detail { get; set; }

    [StringLength(100)]
    public string? ChangedBy { get; set; }
}
