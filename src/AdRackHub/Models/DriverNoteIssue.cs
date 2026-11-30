using System.ComponentModel.DataAnnotations;

namespace AdRackHub.Models;

public class DriverNoteIssue
{
    public int Id { get; set; }

    public DateTime PublishedAt { get; set; } = DateTime.UtcNow;

    [Required]
    [StringLength(200)]
    public string Title { get; set; } = string.Empty;

    public int CoveredThroughLogId { get; set; }

    [StringLength(100)]
    public string? PublishedBy { get; set; }

    public ICollection<DriverNoteIssueLine> Lines { get; set; } = new List<DriverNoteIssueLine>();
}

public class DriverNoteIssueLine
{
    public int Id { get; set; }

    public int DriverNoteIssueId { get; set; }

    public DriverNoteIssue DriverNoteIssue { get; set; } = null!;

    public int ChangeLogId { get; set; }

    public bool Included { get; set; }

    [Required]
    [StringLength(300)]
    public string Routes { get; set; } = string.Empty;

    [Required]
    [StringLength(20)]
    public string DateText { get; set; } = string.Empty;

    [Required]
    [StringLength(500)]
    public string Text { get; set; } = string.Empty;

    public int SortOrder { get; set; }
}
