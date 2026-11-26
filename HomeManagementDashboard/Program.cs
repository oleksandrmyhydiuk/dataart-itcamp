using System.Text.Json.Nodes;
using HomeManagementDashboard.Components;
using HomeManagementDashboard.Data;
using HomeManagementDashboard.Services;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? "Data Source=homemanagement.db";

builder.Services.AddDbContextFactory<HomeManagementDbContext>(options =>
    options.UseSqlite(connectionString));

builder.Services.AddControllers();
builder.Services.AddOpenApi();

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddSingleton<DeviceMonitorService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<DeviceMonitorService>());
builder.Services.AddSingleton<WorkflowEngineService>();
builder.Services.AddSingleton<McpServerService>();

var app = builder.Build();

// Ensure SQLite database schema is initialized and WorkflowEngineService subscribes to telemetry events
using (var scope = app.Services.CreateScope())
{
    var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<HomeManagementDbContext>>();
    using var db = dbFactory.CreateDbContext();
    db.Database.EnsureCreated();
}
_ = app.Services.GetRequiredService<WorkflowEngineService>();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}

app.UseAntiforgery();
app.MapStaticAssets();

app.MapOpenApi();
app.MapControllers();

// Summary endpoint
app.MapGet("/api/dashboard/summary", (DeviceMonitorService monitor, WorkflowEngineService workflows, McpServerService mcp) =>
{
    var devices = monitor.GetDevices();
    var rules = workflows.GetRules();
    return Results.Ok(new
    {
        totalDevices = monitor.TotalCount,
        onlineDevices = monitor.OnlineCount,
        offlineDevices = monitor.OfflineCount,
        lastUpdated = monitor.LastGlobalRefresh,
        mcpToolsCount = mcp.GetTools().Count,
        workflowsCount = rules.Count,
        enabledWorkflowsCount = rules.Count(r => r.IsEnabled),
        devices = devices.Select(d => new
        {
            id = d.Id,
            name = d.EffectiveName,
            endpoint = d.EndpointUrl,
            reportedAddress = d.ReportedAddress,
            isOnline = d.IsOnline,
            responseTimeMs = d.ResponseTimeMs,
            temperatureCelsius = d.TemperatureCelsius,
            humidityPercent = d.HumidityPercent,
            powerWatts = d.PowerWatts,
            co2Ppm = d.Co2Ppm,
            uptimeSeconds = d.UptimeSeconds,
            formattedUptime = d.FormattedUptime,
            actionsCount = d.Actions.Count
        })
    });
});

// Model Context Protocol (MCP) JSON-RPC 2.0 over HTTP endpoint
app.MapPost("/mcp", async (HttpRequest httpRequest, McpServerService mcpServer) =>
{
    var bodyNode = await JsonNode.ParseAsync(httpRequest.Body) as JsonObject;
    if (bodyNode is null)
    {
        return Results.BadRequest(new { error = "Invalid JSON-RPC request body." });
    }

    var response = await mcpServer.HandleJsonRpcAsync(bodyNode);
    return Results.Content(response.ToJsonString(), "application/json");
});

app.MapGet("/mcp/tools", (McpServerService mcpServer) =>
{
    var tools = mcpServer.GetTools().Select(t => new
    {
        name = t.Name,
        description = t.Description,
        inputSchema = t.InputSchema
    });
    return Results.Ok(new { server = "HomeManagement-MCP-Server", protocolVersion = "2024-11-05", tools });
});

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
