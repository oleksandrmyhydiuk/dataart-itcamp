using HomeManagementDashboard.Models;
using HomeManagementDashboard.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace HomeManagement.Tests;

public class DashboardMonitorTests
{
    private static (TestDbContextFactory DbFactory, DeviceMonitorService Service) CreateService()
    {
        var dbFactory = new TestDbContextFactory();
        var configData = new Dictionary<string, string?>
        {
            ["MonitoredDevices:0:Name"] = "Device1",
            ["MonitoredDevices:0:Url"] = "http://localhost:1235",
            ["MonitoredDevices:1:Name"] = "Device2",
            ["MonitoredDevices:1:Url"] = "http://localhost:1237"
        };

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(configData)
            .Build();

        var service = new DeviceMonitorService(dbFactory, configuration, NullLogger<DeviceMonitorService>.Instance);
        return (dbFactory, service);
    }

    [Fact]
    public void Constructor_SeedsAndPersistsConfiguredDevicesInSqlite()
    {
        var (dbFactory, service) = CreateService();
        using var _ = dbFactory;
        using var __ = service;

        var devices = service.GetDevices();
        Assert.Equal(2, service.TotalCount);
        Assert.Equal("Device1", devices[0].EffectiveName);
        Assert.Equal("http://localhost:1235", devices[0].EndpointUrl);
        Assert.Equal("Device2", devices[1].EffectiveName);
        Assert.Equal("http://localhost:1237", devices[1].EndpointUrl);

        using var db = dbFactory.CreateDbContext();
        Assert.Equal(2, db.Devices.Count());
    }

    [Fact]
    public async Task AddUpdateAndRemoveDevice_PersistsChangesInSqlite()
    {
        var (dbFactory, service) = CreateService();
        using var _ = dbFactory;
        using var __ = service;

        var added = await service.AddDeviceAndReturnAsync("http://localhost:1299", "LivingRoomSensor");
        Assert.NotNull(added);
        Assert.Equal(3, service.TotalCount);

        var updated = await service.UpdateDeviceAsync(added!.Id, "KitchenSensor", "http://localhost:1300");
        Assert.NotNull(updated);
        Assert.Equal("KitchenSensor", updated!.ConfiguredName);
        Assert.Equal("http://localhost:1300", updated.EndpointUrl);

        using (var db = dbFactory.CreateDbContext())
        {
            var persisted = db.Devices.Single(d => d.Id == added.Id);
            Assert.Equal("KitchenSensor", persisted.Name);
            Assert.Equal("http://localhost:1300", persisted.EndpointUrl);
        }

        var removed = await service.RemoveDeviceAsync(added.Id);
        Assert.True(removed);
        Assert.Equal(2, service.TotalCount);

        using (var db = dbFactory.CreateDbContext())
        {
            Assert.False(db.Devices.Any(d => d.Id == added.Id));
        }
    }

    [Fact]
    public void FindDevice_LocatesByNameAndByUrl()
    {
        var (dbFactory, service) = CreateService();
        using var _ = dbFactory;
        using var __ = service;

        var byName = service.FindDevice("Device1");
        var byUrl = service.FindDevice("http://localhost:1237/");
        var missing = service.FindDevice("NonExistentDevice99");

        Assert.NotNull(byName);
        Assert.Equal("http://localhost:1235", byName!.EndpointUrl);
        Assert.NotNull(byUrl);
        Assert.Equal("Device2", byUrl!.EffectiveName);
        Assert.Null(missing);
    }

    [Fact]
    public void ExternalLogs_CanBeAddedAndCleared()
    {
        var (dbFactory, service) = CreateService();
        using var _ = dbFactory;
        using var __ = service;

        service.AddExternalLog("TestSource", "UnitTest", "Test log entry");
        Assert.NotEmpty(service.GetActivityLogs());
        Assert.Equal("Test log entry", service.GetActivityLogs()[0].Message);

        service.ClearLogs();
        Assert.Empty(service.GetActivityLogs());
    }

    [Theory]
    [InlineData(0, "0s")]
    [InlineData(125, "2m 05s")]
    [InlineData(3665, "01h 01m 05s")]
    [InlineData(90061, "1d 01h 01m")]
    public void MonitoredDeviceState_FormatsUptimeCorrectly(int seconds, string expected)
    {
        var state = new MonitoredDeviceState
        {
            Id = "dev-1",
            EndpointUrl = "http://localhost:1235",
            UptimeSeconds = seconds
        };

        Assert.Equal(expected, state.FormattedUptime);
    }
}
