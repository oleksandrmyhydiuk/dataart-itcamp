using HomeManagementDashboard.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace HomeManagement.Tests;

/// <summary>
/// Creates an isolated SQLite in-memory database per test so EF Core persistence,
/// foreign keys, and schema creation are tested against real SQLite.
/// </summary>
public sealed class TestDbContextFactory : IDbContextFactory<HomeManagementDbContext>, IDisposable
{
    private readonly SqliteConnection _keepAliveConnection;
    private readonly DbContextOptions<HomeManagementDbContext> _options;

    public TestDbContextFactory()
    {
        _keepAliveConnection = new SqliteConnection("DataSource=:memory:");
        _keepAliveConnection.Open();

        _options = new DbContextOptionsBuilder<HomeManagementDbContext>()
            .UseSqlite(_keepAliveConnection)
            .Options;

        using var db = CreateDbContext();
        db.Database.EnsureCreated();
    }

    public HomeManagementDbContext CreateDbContext() => new(_options);

    public Task<HomeManagementDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(CreateDbContext());

    public void Dispose()
    {
        _keepAliveConnection.Dispose();
    }
}
