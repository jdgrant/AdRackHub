using AdRackHub.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace AdRackHub.Data;

public class ApplicationDbContext : IdentityDbContext<ApplicationUser>
{
    private readonly IHttpContextAccessor? _http;
    private bool _writingChangeLog;

    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options, IHttpContextAccessor? httpContext = null)
        : base(options)
    {
        _http = httpContext;
    }

    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Contact> Contacts => Set<Contact>();
    public DbSet<Models.Route> Routes => Set<Models.Route>();
    public DbSet<Stop> Stops => Set<Stop>();
    public DbSet<StopVisit> StopVisits => Set<StopVisit>();
    public DbSet<StopVisitPhoto> StopVisitPhotos => Set<StopVisitPhoto>();
    public DbSet<CustomerRoute> CustomerRoutes => Set<CustomerRoute>();
    public DbSet<CustomerRouteStop> CustomerRouteStops => Set<CustomerRouteStop>();
    public DbSet<CustomerContract> CustomerContracts => Set<CustomerContract>();
    public DbSet<CustomerContractRoute> CustomerContractRoutes => Set<CustomerContractRoute>();
    public DbSet<BillingRun> BillingRuns => Set<BillingRun>();
    public DbSet<BillingRunInvoice> BillingRunInvoices => Set<BillingRunInvoice>();
    public DbSet<BillingRunInvoiceLine> BillingRunInvoiceLines => Set<BillingRunInvoiceLine>();
    public DbSet<CustomerBrochureScan> CustomerBrochureScans => Set<CustomerBrochureScan>();
    public DbSet<CustomerBrochureInventory> CustomerBrochureInventories => Set<CustomerBrochureInventory>();
    public DbSet<CustomerWarehouseLocation> CustomerWarehouseLocations => Set<CustomerWarehouseLocation>();
    public DbSet<CustomerNote> CustomerNotes => Set<CustomerNote>();
    public DbSet<CustomerTag> CustomerTags => Set<CustomerTag>();
    public DbSet<CustomerNoteSubNote> CustomerNoteSubNotes => Set<CustomerNoteSubNote>();
    public DbSet<CustomerTask> CustomerTasks => Set<CustomerTask>();
    public DbSet<ContractHistoryLine> ContractHistoryLines => Set<ContractHistoryLine>();
    public DbSet<ProfitLossHistoryLine> ProfitLossHistoryLines => Set<ProfitLossHistoryLine>();
    public DbSet<InvoiceReminderTemplate> InvoiceReminderTemplates => Set<InvoiceReminderTemplate>();
    public DbSet<InvoiceReminderTemplateRevision> InvoiceReminderTemplateRevisions => Set<InvoiceReminderTemplateRevision>();
    public DbSet<ChangeLog> ChangeLogs => Set<ChangeLog>();
    public DbSet<DriverNoteIssue> DriverNoteIssues => Set<DriverNoteIssue>();
    public DbSet<DriverNoteIssueLine> DriverNoteIssueLines => Set<DriverNoteIssueLine>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<Customer>(e =>
        {
            e.HasIndex(c => c.CustomerName);
            e.HasIndex(c => c.BrochureCode)
                .IsUnique()
                .HasFilter("[BrochureCode] IS NOT NULL");
            e.Property(c => c.Status).HasConversion<string>();
            e.Property(c => c.Type).HasConversion<string>();
            e.Property(c => c.InvoiceReceiptMethod)
                .HasConversion<string>()
                .HasMaxLength(20);
            e.Property(c => c.Warehouse)
                .HasConversion<string>()
                .HasMaxLength(2);
            e.Property(c => c.WarehouseShelf)
                .HasConversion<string>()
                .HasMaxLength(8);
            e.HasOne(c => c.AccountManager)
                .WithMany()
                .HasForeignKey(c => c.AccountManagerId)
                .OnDelete(DeleteBehavior.SetNull);
            e.HasOne(c => c.ExpandedProspectRoute)
                .WithMany()
                .HasForeignKey(c => c.ExpandedProspectRouteId)
                .OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(c => c.ExpandedProspectRouteId);
        });

        modelBuilder.Entity<Contact>(e =>
        {
            e.Property(c => c.Role).HasConversion<string>();
            e.HasOne(c => c.Customer)
                .WithMany(c => c.Contacts)
                .HasForeignKey(c => c.CustomerId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CustomerBrochureScan>(e =>
        {
            e.HasIndex(s => new { s.CustomerId, s.UploadedAt });
            e.HasOne(s => s.Customer)
                .WithMany(c => c.BrochureScans)
                .HasForeignKey(s => s.CustomerId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CustomerBrochureInventory>(e =>
        {
            e.HasIndex(i => new { i.CustomerId, i.InventoryDate });
            e.Property(i => i.Warehouse)
                .HasConversion<string>()
                .HasMaxLength(2);
            e.Property(i => i.Shelf)
                .HasConversion<string>()
                .HasMaxLength(8);
            e.Property(i => i.Cases)
                .HasColumnType("decimal(8,2)");
            e.Property(i => i.Kind)
                .HasConversion<string>()
                .HasMaxLength(20);
            e.HasOne(i => i.Customer)
                .WithMany(c => c.BrochureInventories)
                .HasForeignKey(i => i.CustomerId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CustomerWarehouseLocation>(e =>
        {
            e.HasIndex(l => new { l.CustomerId, l.SortOrder });
            e.Property(l => l.Warehouse)
                .HasConversion<string>()
                .HasMaxLength(2);
            e.Property(l => l.Shelf)
                .HasConversion<string>()
                .HasMaxLength(8);
            e.HasOne(l => l.Customer)
                .WithMany(c => c.WarehouseLocations)
                .HasForeignKey(l => l.CustomerId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CustomerNote>(e =>
        {
            e.Property(n => n.Kind).HasConversion<string>().HasMaxLength(50);
            e.Property(n => n.Status).HasConversion<string>().HasMaxLength(50);
            e.HasIndex(n => new { n.CustomerId, n.CreatedAt });
            e.HasIndex(n => new { n.Status, n.DueDate });
            e.HasOne(n => n.Customer)
                .WithMany(c => c.Notes)
                .HasForeignKey(n => n.CustomerId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CustomerTag>(e =>
        {
            e.Property(t => t.Name).HasMaxLength(80);
            e.HasIndex(t => new { t.CustomerId, t.Name }).IsUnique();
            e.HasOne(t => t.Customer)
                .WithMany(c => c.Tags)
                .HasForeignKey(t => t.CustomerId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CustomerNoteSubNote>(e =>
        {
            e.HasIndex(s => new { s.CustomerNoteId, s.CreatedAt });
            e.HasOne(s => s.CustomerNote)
                .WithMany(n => n.SubNotes)
                .HasForeignKey(s => s.CustomerNoteId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CustomerTask>(e =>
        {
            e.Property(t => t.Status).HasConversion<string>().HasMaxLength(50);
            e.HasIndex(t => new { t.CustomerId, t.Status, t.DueDate });
            e.HasOne(t => t.Customer)
                .WithMany(c => c.Tasks)
                .HasForeignKey(t => t.CustomerId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Models.Route>(e =>
        {
            e.Property(r => r.Status).HasConversion<string>();
            e.Property(r => r.BillingFrequency).HasConversion<string>();
            e.Property(r => r.Price).HasPrecision(18, 2);
        });

        modelBuilder.Entity<Stop>(e =>
        {
            e.Property(s => s.StopType).HasConversion<string>();
            e.Property(s => s.Status).HasConversion<string>();
            e.HasIndex(s => new { s.RouteId, s.StepNumber });
            e.HasIndex(s => s.PlaceId);
            e.HasOne(s => s.Route)
                .WithMany(r => r.Stops)
                .HasForeignKey(s => s.RouteId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<StopVisit>(e =>
        {
            e.HasIndex(v => new { v.StopId, v.VisitedAt });
            e.HasOne(v => v.Stop)
                .WithMany(s => s.Visits)
                .HasForeignKey(v => v.StopId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<StopVisitPhoto>(e =>
        {
            e.Property(p => p.Kind).HasConversion<string>().HasMaxLength(20);
            e.Property(p => p.OriginalFileName).HasMaxLength(255);
            e.Property(p => p.StoredFileName).HasMaxLength(255);
            e.Property(p => p.ContentType).HasMaxLength(100);
            e.HasIndex(p => p.StopVisitId);
            e.HasOne(p => p.StopVisit)
                .WithMany(v => v.Photos)
                .HasForeignKey(p => p.StopVisitId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CustomerRoute>(e =>
        {
            e.HasIndex(cr => new { cr.CustomerId, cr.RouteId }).IsUnique();
            e.Property(cr => cr.Status).HasConversion<string>();
            e.Property(cr => cr.BillingTerm).HasConversion<string>();
            e.Property(cr => cr.RatePerMonth).HasPrecision(18, 2);
            e.HasOne(cr => cr.Customer)
                .WithMany(c => c.CustomerRoutes)
                .HasForeignKey(cr => cr.CustomerId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasOne(cr => cr.Route)
                .WithMany(r => r.CustomerRoutes)
                .HasForeignKey(cr => cr.RouteId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CustomerRouteStop>(e =>
        {
            e.HasIndex(crs => new { crs.CustomerRouteId, crs.StopId }).IsUnique();
            e.HasOne(crs => crs.CustomerRoute)
                .WithMany(cr => cr.CustomerRouteStops)
                .HasForeignKey(crs => crs.CustomerRouteId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasOne(crs => crs.Stop)
                .WithMany(s => s.CustomerRouteStops)
                .HasForeignKey(crs => crs.StopId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CustomerContract>(e =>
        {
            e.ToTable("CustomerBillings");
            e.Property(b => b.Term).HasConversion<string>();
            e.Property(b => b.ContractName).HasColumnName("BillName");
            e.HasIndex(b => new { b.CustomerId, b.ContractName }).IsUnique();
            e.HasOne(b => b.Customer)
                .WithMany(c => c.Contracts)
                .HasForeignKey(b => b.CustomerId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CustomerContractRoute>(e =>
        {
            e.ToTable("CustomerBillingRoutes");
            e.Property(cbr => cbr.CustomerContractId).HasColumnName("CustomerBillingId");
            e.HasIndex(cbr => new { cbr.CustomerContractId, cbr.RouteId }).IsUnique();
            e.HasOne(cbr => cbr.Contract)
                .WithMany(b => b.ContractRoutes)
                .HasForeignKey(cbr => cbr.CustomerContractId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasOne(cbr => cbr.Route)
                .WithMany()
                .HasForeignKey(cbr => cbr.RouteId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<BillingRun>(e =>
        {
            e.HasIndex(r => new { r.Year, r.Month }).IsUnique();
            e.Property(r => r.Status).HasConversion<string>();
        });

        modelBuilder.Entity<BillingRunInvoice>(e =>
        {
            e.Property(i => i.TotalAmount).HasPrecision(18, 2);
            e.Property(i => i.Status).HasConversion<string>();
            // Multiple invoices per customer/period are allowed (catch-up billing, one invoice per contract send).
            e.HasIndex(i => new { i.BillingRunId, i.CustomerId });
            e.HasOne(i => i.BillingRun)
                .WithMany(r => r.Invoices)
                .HasForeignKey(i => i.BillingRunId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasOne(i => i.Customer)
                .WithMany()
                .HasForeignKey(i => i.CustomerId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<BillingRunInvoiceLine>(e =>
        {
            e.Property(l => l.Amount).HasPrecision(18, 2);
            e.Property(l => l.Term).HasConversion<string>();
            e.HasOne(l => l.BillingRunInvoice)
                .WithMany(i => i.Lines)
                .HasForeignKey(l => l.BillingRunInvoiceId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ProfitLossHistoryLine>(e =>
        {
            e.Property(line => line.Amount).HasPrecision(18, 2);
            e.HasIndex(line => new { line.Year, line.Month, line.Section, line.Category }).IsUnique();
            e.HasIndex(line => new { line.Year, line.Category });
        });

        modelBuilder.Entity<ContractHistoryLine>(e =>
        {
            e.HasIndex(line => line.CustomerId);
            e.HasIndex(line => line.RouteId);
            e.HasIndex(line => new { line.Year, line.Product, line.RouteId });
            e.Property(line => line.MonthlyAmount).HasPrecision(18, 2);
            e.Property(line => line.ContractMonthlyTotal).HasPrecision(18, 2);
            e.HasOne(line => line.Customer)
                .WithMany()
                .HasForeignKey(line => line.CustomerId)
                .OnDelete(DeleteBehavior.SetNull);
            e.HasOne(line => line.Route)
                .WithMany()
                .HasForeignKey(line => line.RouteId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<InvoiceReminderTemplate>(e =>
        {
            e.Property(template => template.Subject).HasMaxLength(300);
            e.Property(template => template.Body).HasMaxLength(8000).HasColumnType("nvarchar(max)");
            e.Property(template => template.UpdatedBy).HasMaxLength(200);
        });

        modelBuilder.Entity<InvoiceReminderTemplateRevision>(e =>
        {
            e.Property(revision => revision.Subject).HasMaxLength(300);
            e.Property(revision => revision.Body).HasMaxLength(8000).HasColumnType("nvarchar(max)");
            e.Property(revision => revision.ChangeKind).HasMaxLength(40);
            e.Property(revision => revision.ChangedBy).HasMaxLength(200);
            e.HasIndex(revision => revision.ChangedAt);
        });

        modelBuilder.Entity<ChangeLog>(e =>
        {
            e.Property(log => log.ChangeType).HasMaxLength(40);
            e.Property(log => log.Action).HasMaxLength(20);
            e.Property(log => log.EntityName).HasMaxLength(80);
            e.Property(log => log.RecordId).HasMaxLength(40);
            e.Property(log => log.Summary).HasMaxLength(500);
            e.Property(log => log.Detail).HasMaxLength(2000);
            e.Property(log => log.ChangedBy).HasMaxLength(100);
            e.HasIndex(log => log.ChangedAt);
            e.HasIndex(log => new { log.ChangeType, log.ChangedAt });
            e.HasIndex(log => log.RouteId);
        });

        modelBuilder.Entity<DriverNoteIssue>(e =>
        {
            e.Property(issue => issue.Title).HasMaxLength(200);
            e.Property(issue => issue.PublishedBy).HasMaxLength(100);
            e.HasIndex(issue => issue.PublishedAt);
        });

        modelBuilder.Entity<DriverNoteIssueLine>(e =>
        {
            e.Property(line => line.Routes).HasMaxLength(300);
            e.Property(line => line.DateText).HasMaxLength(20);
            e.Property(line => line.Text).HasMaxLength(500);
            e.HasIndex(line => line.ChangeLogId);
            e.HasOne(line => line.DriverNoteIssue)
                .WithMany(issue => issue.Lines)
                .HasForeignKey(line => line.DriverNoteIssueId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }

    public override int SaveChanges()
        => SaveChangesAsync(CancellationToken.None).GetAwaiter().GetResult();

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        if (_writingChangeLog)
            return await base.SaveChangesAsync(cancellationToken);

        var pending = ChangeLogRecorder.Collect(this);
        if (pending.Count == 0)
            return await base.SaveChangesAsync(cancellationToken);

        if (!Database.IsRelational() || Database.CurrentTransaction != null)
            return await SaveTrackedChangesAsync(pending, cancellationToken);

        var strategy = Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await Database.BeginTransactionAsync(cancellationToken);
            var count = await SaveTrackedChangesAsync(pending, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return count;
        });
    }

    private async Task<int> SaveTrackedChangesAsync(List<ChangeLogRecorder.PendingChange> pending, CancellationToken cancellationToken)
    {
        var count = await base.SaveChangesAsync(cancellationToken);
        var rows = ChangeLogRecorder.ToRows(pending, ChangedBy(), DateTime.UtcNow);
        if (rows.Count == 0)
            return count;

        _writingChangeLog = true;
        try
        {
            ChangeLogs.AddRange(rows);
            await base.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            _writingChangeLog = false;
        }

        return count;
    }

    private string? ChangedBy()
    {
        var user = _http?.HttpContext?.User;
        if (user?.Identity?.IsAuthenticated != true)
            return null;
        var name = user.Identity?.Name;
        return string.IsNullOrWhiteSpace(name) ? null : name.Trim();
    }
}
