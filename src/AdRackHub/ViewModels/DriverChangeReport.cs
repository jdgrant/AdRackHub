namespace AdRackHub.ViewModels;

public class DriverChangeReport
{
    public string From { get; set; } = string.Empty;
    public string To { get; set; } = string.Empty;
    public int Weeks { get; set; } = 4;
    public string Product { get; set; } = "Exits";
    public int? RouteId { get; set; }
    public string? Error { get; set; }
    public string Note { get; set; } = string.Empty;
    public bool IncludesStopChanges { get; set; }
    public List<DriverChangeRouteOption> RouteOptions { get; set; } = new();
    public List<DriverChangeRouteSection> Routes { get; set; } = new();
}

public class DriverChangeRouteOption
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
}

public class DriverChangeRouteSection
{
    public int RouteId { get; set; }
    public string RouteName { get; set; } = string.Empty;
    public List<DriverChangeLine> Lines { get; set; } = new();
}

public class DriverChangeLine
{
    public string Date { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
}
