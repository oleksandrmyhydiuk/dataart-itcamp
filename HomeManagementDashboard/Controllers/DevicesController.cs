using System.Text.Json;
using HomeManagement.Shared;
using HomeManagementDashboard.Models;
using HomeManagementDashboard.Services;
using HomeManagementDeviceApi;
using Microsoft.AspNetCore.Mvc;

namespace HomeManagementDashboard.Controllers;

public record RegisterDeviceRequest(string EndpointUrl, string? Name = null);
public record UpdateDeviceRequest(string? Name = null, string? EndpointUrl = null);
public record DiscoverDevicesRequest(bool IncludeSubnetScan = false, int[]? Ports = null);
public record ExecuteActionRequest(string ActionName);
public record ExecuteCustomCommandRequest(string FileName, string[]? Arguments = null);

/// <summary>
/// REST Web API controller for discovering, managing, monitoring, and controlling virtual smart home devices.
/// All device metadata, telemetry history, and command logs are persisted in SQLite via Entity Framework Core.
/// </summary>
[ApiController]
[Route("api/devices")]
public class DevicesController : ControllerBase
{
    private readonly DeviceMonitorService _monitor;

    public DevicesController(DeviceMonitorService monitor)
    {
        _monitor = monitor;
    }

    /// <summary>
    /// Lists all managed smart home devices with their current status, telemetry, and available actions.
    /// </summary>
    [HttpGet]
    public IActionResult GetAll([FromQuery] bool onlineOnly = false)
    {
        var devices = _monitor.GetDevices()
            .Where(d => !onlineOnly || d.IsOnline)
            .Select(MapDeviceDto)
            .ToList();

        return Ok(new
        {
            totalCount = _monitor.TotalCount,
            onlineCount = _monitor.OnlineCount,
            offlineCount = _monitor.OfflineCount,
            devices
        });
    }

    /// <summary>
    /// Retrieves detailed information for a specific device by ID, name, or URL.
    /// </summary>
    [HttpGet("{idOrName}")]
    public IActionResult GetById(string idOrName)
    {
        var device = _monitor.FindDevice(idOrName);
        if (device is null)
            return NotFound(new { error = $"Device '{idOrName}' was not found." });

        return Ok(MapDeviceDto(device));
    }

    /// <summary>
    /// Polls live telemetry (/info) from the specified device, persists the snapshot to SQLite, and returns the updated state.
    /// </summary>
    [HttpGet("{idOrName}/info")]
    public async Task<IActionResult> GetLiveInfo(string idOrName, CancellationToken cancellationToken)
    {
        var device = _monitor.FindDevice(idOrName);
        if (device is null)
            return NotFound(new { error = $"Device '{idOrName}' was not found." });

        await _monitor.PollDeviceAsync(device, cancellationToken);
        return Ok(MapDeviceDto(device));
    }

    /// <summary>
    /// Returns the supported remote actions (/config) for the specified device.
    /// </summary>
    [HttpGet("{idOrName}/config")]
    public IActionResult GetConfig(string idOrName)
    {
        var device = _monitor.FindDevice(idOrName);
        if (device is null)
            return NotFound(new { error = $"Device '{idOrName}' was not found." });

        return Ok(new
        {
            id = device.Id,
            name = device.EffectiveName,
            endpointUrl = device.EndpointUrl,
            actions = device.Actions
        });
    }

    /// <summary>
    /// Retrieves historical telemetry records stored in the SQLite database for a device.
    /// </summary>
    [HttpGet("{idOrName}/telemetry")]
    public async Task<IActionResult> GetTelemetryHistory(string idOrName, [FromQuery] int limit = 50)
    {
        var device = _monitor.FindDevice(idOrName);
        if (device is null)
            return NotFound(new { error = $"Device '{idOrName}' was not found." });

        var records = await _monitor.GetTelemetryHistoryAsync(device.Id, limit);
        return Ok(new
        {
            deviceId = device.Id,
            deviceName = device.EffectiveName,
            count = records.Count,
            records
        });
    }

    /// <summary>
    /// Retrieves the persisted command execution audit history from SQLite for a device.
    /// </summary>
    [HttpGet("{idOrName}/commands")]
    public async Task<IActionResult> GetCommandHistory(string idOrName, [FromQuery] int limit = 50)
    {
        var device = _monitor.FindDevice(idOrName);
        if (device is null)
            return NotFound(new { error = $"Device '{idOrName}' was not found." });

        var logs = await _monitor.GetCommandLogsAsync(device.Id, limit);
        return Ok(new
        {
            deviceId = device.Id,
            deviceName = device.EffectiveName,
            count = logs.Count,
            logs
        });
    }

    /// <summary>
    /// Registers a new virtual smart device and persists it to the SQLite database.
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Register([FromBody] RegisterDeviceRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.EndpointUrl))
            return BadRequest(new { error = "EndpointUrl is required." });

        var added = await _monitor.AddDeviceAndReturnAsync(request.EndpointUrl, request.Name);
        if (added is null)
            return Conflict(new { error = $"A device with endpoint '{request.EndpointUrl}' is already registered." });

        return CreatedAtAction(nameof(GetById), new { idOrName = added.Id }, MapDeviceDto(added));
    }

    /// <summary>
    /// Updates a managed device's name or endpoint URL in the SQLite database.
    /// </summary>
    [HttpPut("{id}")]
    public async Task<IActionResult> Update(string id, [FromBody] UpdateDeviceRequest request)
    {
        var updated = await _monitor.UpdateDeviceAsync(id, request.Name, request.EndpointUrl);
        if (updated is null)
            return NotFound(new { error = $"Device '{id}' was not found." });

        return Ok(MapDeviceDto(updated));
    }

    /// <summary>
    /// Deletes a managed device and its stored telemetry/command logs from SQLite.
    /// </summary>
    [HttpDelete("{id}")]
    public async Task<IActionResult> Delete(string id)
    {
        var removed = await _monitor.RemoveDeviceAsync(id);
        if (!removed)
            return NotFound(new { error = $"Device '{id}' was not found." });

        return NoContent();
    }

    /// <summary>
    /// Discovers virtual smart devices on localhost ports and optionally across the local network subnet,
    /// persisting newly found devices into SQLite.
    /// </summary>
    [HttpPost("discover")]
    public async Task<IActionResult> Discover([FromBody] DiscoverDevicesRequest? request, CancellationToken cancellationToken)
    {
        var includeSubnet = request?.IncludeSubnetScan ?? false;
        var newlyDiscovered = await _monitor.DiscoverDevicesAsync(includeSubnet, request?.Ports, cancellationToken);
        await _monitor.RefreshAllAsync(cancellationToken);

        return Ok(new
        {
            scannedSubnet = includeSubnet ? NetworkManager.GetLocalSubnet() + "0/24" : "localhost only",
            newlyDiscoveredCount = newlyDiscovered.Count,
            newlyDiscovered = newlyDiscovered.Select(MapDeviceDto),
            totalDevices = _monitor.TotalCount,
            onlineDevices = _monitor.OnlineCount
        });
    }

    /// <summary>
    /// Executes a named action advertised by the device's /config endpoint (e.g., INFO, Start Calculator, Get Motion).
    /// </summary>
    [HttpPost("{idOrName}/execute")]
    public async Task<IActionResult> ExecuteAction(string idOrName, [FromBody] ExecuteActionRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.ActionName))
            return BadRequest(new { error = "ActionName is required." });

        var device = _monitor.FindDevice(idOrName);
        if (device is null)
            return NotFound(new { error = $"Device '{idOrName}' was not found." });

        var matched = device.Actions.FirstOrDefault(a =>
            string.Equals(a.Action, request.ActionName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a.Command, request.ActionName, StringComparison.OrdinalIgnoreCase) ||
            a.Action.Contains(request.ActionName, StringComparison.OrdinalIgnoreCase))
            ?? new DeviceAction(
                request.ActionName,
                request.ActionName.Equals("info", StringComparison.OrdinalIgnoreCase) ? CommandType.Get : CommandType.Post,
                request.ActionName.ToLowerInvariant());

        var output = await _monitor.ExecuteActionAsync(device, matched);
        return Ok(new
        {
            deviceId = device.Id,
            deviceName = device.EffectiveName,
            action = matched.Action,
            success = !device.LastActionIsError,
            output
        });
    }

    /// <summary>
    /// Executes a custom command (POST /command) on the specified device and logs it to SQLite.
    /// </summary>
    [HttpPost("{idOrName}/command")]
    public async Task<IActionResult> ExecuteCustomCommand(string idOrName, [FromBody] ExecuteCustomCommandRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.FileName))
            return BadRequest(new { error = "FileName is required." });

        var device = _monitor.FindDevice(idOrName);
        if (device is null)
            return NotFound(new { error = $"Device '{idOrName}' was not found." });

        var cmdPayload = JsonSerializer.Serialize(new Command(request.FileName)
        {
            Arguments = request.Arguments ?? Array.Empty<string>()
        });

        var action = new DeviceAction($"Custom: {request.FileName}", CommandType.Post, "command", cmdPayload);
        var output = await _monitor.ExecuteActionAsync(device, action);

        return Ok(new
        {
            deviceId = device.Id,
            deviceName = device.EffectiveName,
            command = request.FileName,
            arguments = request.Arguments ?? Array.Empty<string>(),
            success = !device.LastActionIsError,
            output
        });
    }

    /// <summary>
    /// Sends a restart command (POST /restart) to the specified device.
    /// </summary>
    [HttpPost("{idOrName}/restart")]
    public async Task<IActionResult> Restart(string idOrName)
    {
        var device = _monitor.FindDevice(idOrName);
        if (device is null)
            return NotFound(new { error = $"Device '{idOrName}' was not found." });

        var output = await _monitor.ExecuteActionAsync(device, new DeviceAction("RESTART", CommandType.Post, "restart"));
        return Ok(new { deviceId = device.Id, action = "RESTART", success = !device.LastActionIsError, output });
    }

    /// <summary>
    /// Sends a shutdown command (POST /shutdown) to the specified device.
    /// </summary>
    [HttpPost("{idOrName}/shutdown")]
    public async Task<IActionResult> Shutdown(string idOrName)
    {
        var device = _monitor.FindDevice(idOrName);
        if (device is null)
            return NotFound(new { error = $"Device '{idOrName}' was not found." });

        var output = await _monitor.ExecuteActionAsync(device, new DeviceAction("SHUTDOWN", CommandType.Post, "shutdown"));
        return Ok(new { deviceId = device.Id, action = "SHUTDOWN", success = !device.LastActionIsError, output });
    }

    private static object MapDeviceDto(MonitoredDeviceState d) => new
    {
        id = d.Id,
        name = d.EffectiveName,
        configuredName = d.ConfiguredName,
        endpointUrl = d.EndpointUrl,
        reportedAddress = d.ReportedAddress,
        isOnline = d.IsOnline,
        responseTimeMs = d.ResponseTimeMs,
        temperatureCelsius = d.TemperatureCelsius,
        humidityPercent = d.HumidityPercent,
        powerWatts = d.PowerWatts,
        co2Ppm = d.Co2Ppm,
        uptimeSeconds = d.UptimeSeconds,
        formattedUptime = d.FormattedUptime,
        lastChecked = d.LastCheckedLocal,
        lastOnline = d.LastOnlineLocal,
        actions = d.Actions
    };
}
