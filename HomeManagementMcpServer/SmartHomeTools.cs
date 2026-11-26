using System.ComponentModel;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using HomeManagement.Shared;
using ModelContextProtocol.Server;

namespace HomeManagementMcpServer;

/// <summary>
/// HTTP client helper that talks to the HomeManagement Web API (default: http://localhost:5180)
/// with direct device API fallback if the central Web API is not running.
/// </summary>
public class SmartHomeApiClient
{
    private readonly HttpClient _http;
    private readonly string _hubBaseUrl;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    public SmartHomeApiClient(HttpClient http)
    {
        _http = http;
        _hubBaseUrl = (Environment.GetEnvironmentVariable("HOMEMANAGEMENT_API_URL") ?? "http://localhost:5180").TrimEnd('/');
    }

    public async Task<string> DiscoverDevicesAsync(bool includeSubnetScan, CancellationToken ct)
    {
        try
        {
            using var resp = await _http.PostAsJsonAsync(
                $"{_hubBaseUrl}/api/devices/discover",
                new { includeSubnetScan },
                ct);
            if (resp.IsSuccessStatusCode)
            {
                return await resp.Content.ReadAsStringAsync(ct);
            }
        }
        catch
        {
            // Fallback to direct localhost device probing
        }

        var ports = new[] { 1235, 1237, 1238, 1239 };
        var found = new List<object>();
        foreach (var port in ports)
        {
            var url = $"http://localhost:{port}";
            try
            {
                var info = await _http.GetFromJsonAsync<DeviceInfo>($"{url}/info", JsonOptions, ct);
                if (info is not null)
                {
                    var cfg = await _http.GetFromJsonAsync<DeviceConfig>($"{url}/config", JsonOptions, ct);
                    found.Add(new { name = info.Name, endpointUrl = url, address = info.Address, metrics = info.Metrics, actions = cfg?.Actions });
                }
            }
            catch
            {
                // Port offline
            }
        }

        return JsonSerializer.Serialize(new { source = "direct-fallback", discoveredCount = found.Count, devices = found }, JsonOptions);
    }

    public async Task<string> ListDevicesAsync(bool onlineOnly, CancellationToken ct)
    {
        try
        {
            return await _http.GetStringAsync($"{_hubBaseUrl}/api/devices?onlineOnly={onlineOnly.ToString().ToLowerInvariant()}", ct);
        }
        catch
        {
            return await DiscoverDevicesAsync(false, ct);
        }
    }

    public async Task<string> GetDeviceInfoAsync(string device, CancellationToken ct)
    {
        try
        {
            return await _http.GetStringAsync($"{_hubBaseUrl}/api/devices/{Uri.EscapeDataString(device)}/info", ct);
        }
        catch
        {
            var directUrl = ResolveDirectDeviceUrl(device);
            var info = await _http.GetFromJsonAsync<DeviceInfo>($"{directUrl}/info", JsonOptions, ct);
            return JsonSerializer.Serialize(info, JsonOptions);
        }
    }

    public async Task<string> RegisterDeviceAsync(string endpointUrl, string? name, CancellationToken ct)
    {
        using var resp = await _http.PostAsJsonAsync($"{_hubBaseUrl}/api/devices", new { endpointUrl, name }, ct);
        return await resp.Content.ReadAsStringAsync(ct);
    }

    public async Task<string> ExecuteDeviceActionAsync(string device, string actionName, CancellationToken ct)
    {
        try
        {
            using var resp = await _http.PostAsJsonAsync(
                $"{_hubBaseUrl}/api/devices/{Uri.EscapeDataString(device)}/execute",
                new { actionName },
                ct);
            return await resp.Content.ReadAsStringAsync(ct);
        }
        catch
        {
            var directUrl = ResolveDirectDeviceUrl(device);
            var cfg = await _http.GetFromJsonAsync<DeviceConfig>($"{directUrl}/config", JsonOptions, ct);
            var matched = cfg?.Actions.FirstOrDefault(a =>
                string.Equals(a.Action, actionName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(a.Command, actionName, StringComparison.OrdinalIgnoreCase) ||
                a.Action.Contains(actionName, StringComparison.OrdinalIgnoreCase))
                ?? new DeviceAction(actionName, CommandType.Get, "info");

            var target = $"{directUrl}/{matched.Command.TrimStart('/')}";
            using var resp = matched.CommandType == CommandType.Get
                ? await _http.GetAsync(target, ct)
                : await _http.PostAsync(target, new StringContent(matched.CommandArgs ?? string.Empty, Encoding.UTF8, "application/json"), ct);

            return await resp.Content.ReadAsStringAsync(ct);
        }
    }

    public async Task<string> GetTelemetryHistoryAsync(string device, int limit, CancellationToken ct)
    {
        return await _http.GetStringAsync($"{_hubBaseUrl}/api/devices/{Uri.EscapeDataString(device)}/telemetry?limit={limit}", ct);
    }

    public async Task<string> ListWorkflowsAsync(CancellationToken ct)
    {
        return await _http.GetStringAsync($"{_hubBaseUrl}/api/workflows", ct);
    }

    public async Task<string> TriggerWorkflowAsync(string workflowId, CancellationToken ct)
    {
        using var resp = await _http.PostAsync($"{_hubBaseUrl}/api/workflows/{Uri.EscapeDataString(workflowId)}/trigger", null, ct);
        return await resp.Content.ReadAsStringAsync(ct);
    }

    private static string ResolveDirectDeviceUrl(string device)
    {
        if (device.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            device.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return device.TrimEnd('/');
        }
        return device.Contains('2') ? "http://localhost:1237" : "http://localhost:1235";
    }
}

/// <summary>
/// Official Microsoft ModelContextProtocol (MCP) server tools for discovering and interacting with smart home devices.
/// </summary>
[McpServerToolType]
public static class SmartHomeTools
{
    [McpServerTool, Description("Discovers available virtual smart home devices on localhost ports and optionally across the local LAN subnet.")]
    public static Task<string> DiscoverDevices(
        SmartHomeApiClient apiClient,
        [Description("Set to true to also scan the local network subnet (e.g. 192.168.x.1-254).")] bool includeSubnetScan = false,
        CancellationToken cancellationToken = default)
        => apiClient.DiscoverDevicesAsync(includeSubnetScan, cancellationToken);

    [McpServerTool, Description("Lists all managed smart home devices with their online status, sensors (Temperature, Humidity, Power, CO2), and available actions.")]
    public static Task<string> ListDevices(
        SmartHomeApiClient apiClient,
        [Description("If true, returns only currently online devices.")] bool onlineOnly = false,
        CancellationToken cancellationToken = default)
        => apiClient.ListDevicesAsync(onlineOnly, cancellationToken);

    [McpServerTool, Description("Retrieves live telemetry (/info) and configuration (/config) for a specific smart home device.")]
    public static Task<string> GetDeviceInfo(
        SmartHomeApiClient apiClient,
        [Description("Device ID, name (e.g. 'Device1', 'Device2'), or endpoint URL.")] string device,
        CancellationToken cancellationToken = default)
        => apiClient.GetDeviceInfoAsync(device, cancellationToken);

    [McpServerTool, Description("Registers a new virtual smart home device in the SQLite database.")]
    public static Task<string> RegisterDevice(
        SmartHomeApiClient apiClient,
        [Description("Base HTTP/HTTPS URL of the smart device (e.g. 'http://localhost:1235').")] string endpointUrl,
        [Description("Optional friendly display name for the device.")] string? name = null,
        CancellationToken cancellationToken = default)
        => apiClient.RegisterDeviceAsync(endpointUrl, name, cancellationToken);

    [McpServerTool, Description("Executes a supported action or command on a smart home device (e.g. 'INFO', 'Start Calculator', 'Get Motion', 'Start Notepad', 'Start Paint', 'RESTART', 'SHUTDOWN').")]
    public static Task<string> ExecuteDeviceAction(
        SmartHomeApiClient apiClient,
        [Description("Target device ID, name (e.g. 'Device1'), or URL.")] string device,
        [Description("Name of the action from /config to execute.")] string actionName,
        CancellationToken cancellationToken = default)
        => apiClient.ExecuteDeviceActionAsync(device, actionName, cancellationToken);

    [McpServerTool, Description("Retrieves historical telemetry snapshots stored in SQLite for a specific smart home device.")]
    public static Task<string> GetDeviceTelemetryHistory(
        SmartHomeApiClient apiClient,
        [Description("Device ID or name (e.g. 'Device1').")] string device,
        [Description("Maximum number of records to return (default 20).")] int limit = 20,
        CancellationToken cancellationToken = default)
        => apiClient.GetTelemetryHistoryAsync(device, limit, cancellationToken);

    [McpServerTool, Description("Lists all smart home automation workflow scenarios (triggers, conditions, and actions) stored in the database.")]
    public static Task<string> ListWorkflows(
        SmartHomeApiClient apiClient,
        CancellationToken cancellationToken = default)
        => apiClient.ListWorkflowsAsync(cancellationToken);

    [McpServerTool, Description("Manually triggers a smart home automation workflow scenario by ID or name.")]
    public static Task<string> TriggerWorkflow(
        SmartHomeApiClient apiClient,
        [Description("Workflow ID or name (e.g. 'wf-temp-guard').")] string workflowId,
        CancellationToken cancellationToken = default)
        => apiClient.TriggerWorkflowAsync(workflowId, cancellationToken);
}
