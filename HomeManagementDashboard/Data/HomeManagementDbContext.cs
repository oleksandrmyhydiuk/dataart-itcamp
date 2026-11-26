using Microsoft.EntityFrameworkCore;

namespace HomeManagementDashboard.Data;

/// <summary>
/// Entity Framework Core database context for persisting smart home devices,
/// telemetry history, command audit logs, and workflow automation rules.
/// </summary>
public class HomeManagementDbContext : DbContext
{
    public HomeManagementDbContext(DbContextOptions<HomeManagementDbContext> options)
        : base(options)
    {
    }

    public DbSet<DeviceEntity> Devices => Set<DeviceEntity>();
    public DbSet<TelemetryRecordEntity> TelemetryRecords => Set<TelemetryRecordEntity>();
    public DbSet<CommandLogEntity> CommandLogs => Set<CommandLogEntity>();
    public DbSet<WorkflowRuleEntity> WorkflowRules => Set<WorkflowRuleEntity>();
    public DbSet<WorkflowExecutionEntity> WorkflowExecutions => Set<WorkflowExecutionEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<DeviceEntity>(entity =>
        {
            entity.HasIndex(e => e.EndpointUrl).IsUnique();
            entity.HasMany(e => e.TelemetryRecords)
                  .WithOne(t => t.Device)
                  .HasForeignKey(t => t.DeviceId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(e => e.CommandLogs)
                  .WithOne(c => c.Device)
                  .HasForeignKey(c => c.DeviceId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TelemetryRecordEntity>(entity =>
        {
            entity.HasIndex(e => new { e.DeviceId, e.TimestampUtc });
        });

        modelBuilder.Entity<CommandLogEntity>(entity =>
        {
            entity.HasIndex(e => new { e.DeviceId, e.ExecutedAtUtc });
        });

        modelBuilder.Entity<WorkflowExecutionEntity>(entity =>
        {
            entity.HasIndex(e => e.TimestampUtc);
        });
    }
}
