namespace AdRackHub.ViewModels;

public class DriverNoteCandidate
{
    public string Key { get; set; } = string.Empty;
    public int ChangeLogId { get; set; }
    public string Date { get; set; } = string.Empty;
    public string Routes { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
}

public class DriverNotesDraftPage
{
    public int CoveredThroughLogId { get; set; }
    public string? PreviousTitle { get; set; }
    public string? PreviousPublishedOn { get; set; }
    public int? PreviousIssueId { get; set; }
    public List<DriverNoteCandidate> Items { get; set; } = new();
    public List<DriverNoteIssueSummary> EarlierNotes { get; set; } = new();
}

public class DriverNoteIssueSummary
{
    public int Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string PublishedOn { get; set; } = string.Empty;
    public int IncludedCount { get; set; }
}

public class DriverNoteDocumentPage
{
    public int Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string PublishedOn { get; set; } = string.Empty;
    public string? Since { get; set; }
    public List<DriverNoteDocumentSection> Sections { get; set; } = new();
}

public class DriverNoteDocumentSection
{
    public string RouteName { get; set; } = string.Empty;
    public List<DriverChangeLine> Lines { get; set; } = new();
}

public class DriverNotesPendingDto
{
    public string Window { get; set; } = string.Empty;
    public string? PreviousTitle { get; set; }
    public string? PreviousPublishedOn { get; set; }
    public int Count { get; set; }
    public List<DriverNoteCandidate> Items { get; set; } = new();
}

public class DriverNotesPublishResultDto
{
    public int IssueId { get; set; }
    public string Title { get; set; } = string.Empty;
    public int Sent { get; set; }
    public int Ignored { get; set; }
    public string HubUrl { get; set; } = string.Empty;
}

public class DriverNotesRecentDto
{
    public int Count { get; set; }
    public List<DriverNoteDocumentPage> Updates { get; set; } = new();
}
