using System.ComponentModel.DataAnnotations;

namespace AdRackHub.Models;

public class CustomerTag
{
    public const string PreviousCustomer = "Previous Customer";

    public int Id { get; set; }

    public int CustomerId { get; set; }

    [Required]
    [StringLength(80)]
    public string Name { get; set; } = string.Empty;

    public Customer Customer { get; set; } = null!;
}
