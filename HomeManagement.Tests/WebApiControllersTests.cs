using HomeManagementDashboard.Controllers;
using HomeManagementDashboard.Models;
using HomeManagementDashboard.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace HomeManagement.Tests;

public class WebApiControllersTests
{
    private static (TestDbContextFactory DbFactory, DeviceMonitorService Monitor, WorkflowEngineService Workflows) CreateServices()
    {
        var dbFactory = new TestDbContextFactory();
        var configuration = new ConfigurationBuilder().Build();
        var monitor = new DeviceMonitorService(dbFactory, configuration, NullLogger<DeviceMonitorService>.Instance);
        var workflows = new WorkflowEngineService(dbFactory, monitor);
        return (dbFactory, monitor, workflows);
    }

    [Fact]
    public async Task DevicesController_CrudAndTelemetryEndpoints_WorkWithSqlite()
    {
        var (dbFactory, monitor, workflows) = CreateServices();
        using var _ = dbFactory;
        using var __ = monitor;
        using var ___ = workflows;

        var controller = new DevicesController(monitor);

        // GET /api/devices
        var getAllResult = Assert.IsType<OkObjectResult>(controller.GetAll());
        Assert.NotNull(getAllResult.Value);

        // POST /api/devices
        var createResult = Assert.IsType<CreatedAtActionResult>(
            await controller.Register(new RegisterDeviceRequest("http://localhost:1295", "GarageSensor")));
        Assert.NotNull(createResult.Value);

        // Duplicate registration returns 409 Conflict
        Assert.IsType<ConflictObjectResult>(
            await controller.Register(new RegisterDeviceRequest("http://localhost:1295", "GarageSensor")));

        var created = monitor.FindDevice("GarageSensor");
        Assert.NotNull(created);

        // GET /api/devices/{id}/telemetry
        var telemetryResult = Assert.IsType<OkObjectResult>(await controller.GetTelemetryHistory(created!.Id));
        Assert.NotNull(telemetryResult.Value);

        // PUT /api/devices/{id}
        Assert.IsType<OkObjectResult>(
            await controller.Update(created.Id, new UpdateDeviceRequest("GarageSensorUpdated", null)));
        Assert.Equal("GarageSensorUpdated", monitor.FindDevice(created.Id)!.ConfiguredName);

        // DELETE /api/devices/{id}
        Assert.IsType<NoContentResult>(await controller.Delete(created.Id));
        Assert.Null(monitor.FindDevice(created.Id));
    }

    [Fact]
    public async Task WorkflowsController_CrudAndTriggerEndpoints_WorkWithSqlite()
    {
        var (dbFactory, monitor, workflows) = CreateServices();
        using var _ = dbFactory;
        using var __ = monitor;
        using var ___ = workflows;

        var controller = new WorkflowsController(workflows);

        var createResult = Assert.IsType<CreatedResult>(controller.Create(new CreateWorkflowRequest(
            Name: "API Test Scenario",
            Description: "Created via REST API",
            TriggerType: WorkflowTriggerType.ManualOnly,
            TriggerDeviceFilter: "*",
            ConditionField: WorkflowMetricField.TemperatureCelsius,
            ConditionOperator: ComparisonOperator.GreaterThan,
            ConditionTargetValue: "40",
            ActionType: WorkflowActionType.DashboardNotification,
            ActionTargetDevice: "*",
            ActionCommand: "Alert",
            NotificationMessage: "REST API trigger worked!")));

        var rule = Assert.IsType<WorkflowRule>(createResult.Value);

        Assert.IsType<OkObjectResult>(controller.Toggle(rule.Id));
        Assert.IsType<OkObjectResult>(await controller.Trigger(rule.Id));
        Assert.IsType<NoContentResult>(controller.Delete(rule.Id));
        Assert.IsType<NotFoundObjectResult>(controller.Delete(rule.Id));
    }
}
