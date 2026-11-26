# HomeManagement — Smart Home Device API, Monitoring Dashboard, Workflow Engine & MCP Server

[![.NET 11.0](https://img.shields.io/badge/.NET-11.0-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
[![Blazor Interactive Server](https://img.shields.io/badge/UI-Blazor%20Server-512BD4?logo=blazor)](https://learn.microsoft.com/aspnet/core/blazor/)
[![Protocol-MCP](https://img.shields.io/badge/AI-Model%20Context%20Protocol%20(MCP)-0ea5e9)](https://modelcontextprotocol.io/)
[![License: MIT](https://img.shields.io/badge/License-MIT-10b981.svg)](LICENSE)

A complete **Smart Home Device Management & Automation Platform** built with **.NET 11.0** for the **DataArt IT Camp**.  
The solution combines a lightweight IoT device emulator API, a real-time **Blazor Monitoring Dashboard**, a rule-based **Workflow Automation Engine** (`Trigger → Condition → Action`), and a **Model Context Protocol (MCP) Server** (`stdio` & `HTTP JSON-RPC 2.0`) enabling AI agents to discover and control smart home devices.

---

## Architecture Overview

```mermaid
flowchart LR
    subgraph Devices["Smart Home Devices (HomeManagementDeviceApi)"]
        D1["Device1 (Ports 1234/1235)"]
        D2["Device2 (Ports 1236/1237)"]
    end

    subgraph Hub["HomeManagementDashboard (Port 5180)"]
        MON["DeviceMonitorService (Polling & Telemetry)"]
        WF["WorkflowEngineService (Triggers → Conditions → Actions)"]
        UI["Blazor Interactive UI (Charts, Controls, Logs)"]
        MCP_HTTP["HTTP MCP Server (/mcp JSON-RPC 2.0)"]
    end

    subgraph AI["AI Clients & External Tools"]
        MCP_STDIO["HomeManagementMcpServer (stdio JSON-RPC 2.0)"]
        AGENT["AI Client (Claude / Cursor / VS Code / Antigravity)"]
    end

    MON <-->|"GET /info, /config & POST /command"| D1
    MON <-->|"GET /info, /config & POST /command"| D2
    MON -->|"Telemetry Events"| WF
    WF -->|"Automated Actions"| MON
    UI <--> MON
    UI <--> WF
    UI <--> MCP_HTTP
    MCP_HTTP <--> MON
    MCP_HTTP <--> WF
    AGENT <-->|"stdio"| MCP_STDIO
    AGENT <-->|"HTTP POST /mcp"| MCP_HTTP
    MCP_STDIO <-->|"HTTP /info, /config, /command"| D1
    MCP_STDIO <-->|"HTTP /info, /config, /command"| D2
```

---

## Solution Structure (`HomeManagement.slnx`)

| Project | Type | Description |
| :--- | :--- | :--- |
| **`HomeManagementDeviceApi`** | ASP.NET Core Minimal API | Simulates virtual smart home IoT devices (`Device1`, `Device2`, etc.), exposing live hardware/environmental telemetry (`/info`), supported capabilities (`/config`), and remote command execution (`/command`, `/restart`, `/shutdown`). |
| **`HomeManagementDashboard`** | ASP.NET Core Web API + Blazor Server + EF Core SQLite | Full **REST Web API** (`DevicesController`, `WorkflowsController`, OpenAPI `/openapi/v1.json`), **Entity Framework Core + SQLite** persistence (`Devices`, `TelemetryRecords`, `CommandLogs`, `WorkflowRules`, `WorkflowExecutions`), local & subnet **device discovery**, real-time **Blazor Monitoring Dashboard**, and **Workflow Engine**. |
| **`HomeManagementMcpServer`** | .NET Console App (`ModelContextProtocol` SDK) | Official Microsoft **`ModelContextProtocol`** (`stdio`) MCP server using `AddMcpServer().WithStdioServerTransport().WithToolsFromAssembly()` and `[McpServerToolType]` / `[McpServerTool]` attributes to let AI clients discover devices, query telemetry, and execute commands. |
| **`HomeManagement.Tests`** | xUnit Test Project | Automated unit and integration test suite running against real in-memory SQLite (`EF Core`), covering multi-sensor telemetry, REST Web API controllers, device CRUD, `WorkflowEngineService`, and MCP handlers. |

---

## Key Features

### 1. Real-Time Multi-Sensor Device Monitoring Dashboard
- **Multi-Sensor Telemetry**: Each smart home device reports 5 live hardware/environmental metrics via `GET /info`:
  - **Temperature (`Temperature`, `°C`)** — thermal sensor reading;
  - **Relative Humidity (`Humidity`, `%`)** — ambient humidity level;
  - **Power Consumption (`PowerWatts`, `W`)** — active electrical load;
  - **Air Quality (`Co2Ppm`, `ppm`)** — indoor CO₂ concentration;
  - **System Uptime (`UptimeSeconds`, `s`)** — continuous operation time.
- **Live Fleet KPIs**: Displays the **number of online devices**, offline device alerts, network availability percentage, average climate readings (`°C` & `%`), total power draw (`W`), and average CO₂ (`ppm`).
- **Interactive Telemetry Visualization**: Multi-series real-time **SVG Sensor Trend Chart** with instant switching between **Temperature (`°C`)**, **Humidity (`%`)**, **Power (`W`)**, and **CO₂ (`ppm`)**, alongside comparative device uptime bars.
- **Interactive Device Control Cards**: Shows each device's online status, endpoint URL, local IP address, progress bars for all 4 environmental sensors, formatted uptime, and one-click buttons for all actions advertised by `/config` (`INFO`, `Start Notepad`, `Start Calculator`, `Get Motion`, `Start Paint`, `RESTART`, `SHUTDOWN`) with inline command output.
- **Auto-Discovery & Custom Endpoints**: Scan standard local ports (`1234–1239`, `5000–5001`) with one click or register custom device URLs dynamically.

### 2. Smart Home Workflow Engine (`Trigger → Condition → Action`)
- **Event Triggers (`WHEN`)**:
  - `TelemetryUpdate` — evaluated on every device telemetry poll;
  - `DeviceBecameOnline` — triggered when a device connects to the network;
  - `DeviceBecameOffline` — triggered when a device goes offline;
  - `ManualOnly` — triggered on-demand by the user or an AI agent.
- **Configurable Conditions (`IF`)**:
  - Evaluates `TemperatureCelsius`, `HumidityPercent`, `PowerWatts`, `Co2Ppm`, `UptimeSeconds`, `ResponseTimeMs`, `IsOnline`, or `OnlineDevicesCount` using comparison operators (`>`, `>=`, `<`, `<=`, `==`, `!=`).
- **Automated Actions (`THEN`)**:
  - Executes any remote device command (`POST /command`, `GET /info`, `/restart`, `/shutdown`) or posts a system alert to the dashboard activity log.
  - Built-in cooldown protection (`CooldownSeconds`), manual test execution, and a full execution audit trail.

### 3. AI Integration — Model Context Protocol (MCP) Server
Provides both **stdio** (`HomeManagementMcpServer`) and **HTTP JSON-RPC 2.0** (`POST http://localhost:5180/mcp`) transports:
- `discover_devices` — Scans local ports to discover active smart home devices and their capabilities.
- `list_devices` — Lists all monitored devices with online status, temperature, uptime, and available commands.
- `get_device_details` / `get_device_info` — Retrieves real-time `/info` and `/config` for a specific device.
- `execute_device_action` — Executes an action or command on a target device and returns `stdout`/`stderr`.
- `list_workflows` — Lists all configured smart home automation rules.
- `create_workflow` — Creates a new `Trigger → Condition → Action` automation rule.
- `trigger_workflow` — Manually executes an automation workflow by ID or name.

---

## Prerequisites

- **[.NET 11.0 SDK](https://dotnet.microsoft.com/download/dotnet/11.0)** (`11.0.100` or newer)

Verify your SDK installation:
```bash
dotnet --list-sdks
```

---

## Getting Started (Build & Run)

### 1. Build the Entire Solution
From the repository root directory:
```bash
dotnet build HomeManagement.slnx
```

### 2. Start the Emulated Smart Home Devices (`Device1` & `Device2`)
Open two terminal windows in the `HomeManagementDeviceApi` folder:

**Terminal 1 (`Device1` — listens on `https://localhost:1234` and `http://localhost:1235`):**
```bash
cd HomeManagementDeviceApi
dotnet run --no-build --launch-profile Device1
```

**Terminal 2 (`Device2` — listens on `https://localhost:1236` and `http://localhost:1237`):**
```bash
cd HomeManagementDeviceApi
dotnet run --no-build --launch-profile Device2
```

Verify the device endpoints in your browser:
- `http://localhost:1235/info` and `http://localhost:1235/config`
- `http://localhost:1237/info` and `http://localhost:1237/config`

### 3. Start the Monitoring Dashboard, Workflow Engine & HTTP MCP Server
Open a third terminal window:
```bash
cd HomeManagementDashboard
dotnet run --no-build
```

Open **`http://localhost:5180`** in your browser:
- **Tab 1 — `📡 Моніторинг та телеметрія`**: Live online device count, temperature charts, device status cards, and remote action buttons.
- **Tab 2 — `⚡ Workflow Engine`**: Create, toggle, and test smart home automation scenarios.
- **Tab 3 — `🤖 AI Integration & MCP Server`**: Built-in AI natural-language assistant and interactive MCP JSON-RPC tool inspector.

---

## Connecting External AI Clients via MCP

Add the following configuration to your AI client (`mcp.json`, `claude_desktop_config.json`, Cursor, VS Code Copilot, or Antigravity IDE):

```json
{
  "mcpServers": {
    "smart-home-stdio": {
      "command": "dotnet",
      "args": [
        "run",
        "--no-build",
        "--project",
        "HomeManagementMcpServer/HomeManagementMcpServer.csproj"
      ]
    },
    "smart-home-http": {
      "url": "http://localhost:5180/mcp"
    }
  }
}
```

Test the standalone `stdio` MCP server directly from the terminal:
```powershell
'{"jsonrpc":"2.0","id":1,"method":"tools/list"}' | dotnet run --no-build --project HomeManagementMcpServer
```

---

## REST & MCP Endpoints Reference

### Device API (`HomeManagementDeviceApi`)
| Method | Endpoint | Description |
| :--- | :--- | :--- |
| `GET` | `/info` | Returns `DeviceInfo` (`Name`, `Address`, `Metrics`: `UptimeSeconds`, `Temperature`). |
| `GET` | `/config` | Returns `DeviceConfig` (`Name`, `Address`, `Actions`). |
| `POST` | `/command` | Executes a configured process (`FileName`, `Arguments`) and returns its output. |
| `POST` | `/restart` | Triggers device reboot command. |
| `POST` | `/shutdown` | Triggers device shutdown command. |

### Hub REST Web API, SQLite Database & MCP Endpoints (`HomeManagementDashboard`)
| Method | Endpoint | Description |
| :--- | :--- | :--- |
| `GET` | `/` | Interactive Blazor Monitoring Dashboard, Workflow Builder & AI Assistant UI. |
| `GET` | `/openapi/v1.json` | Auto-generated OpenAPI 3.x specification for all REST API endpoints. |
| `GET` | `/api/devices` | Lists all managed smart devices stored in SQLite (supports `?onlineOnly=true`). |
| `POST` | `/api/devices` | Registers a new virtual smart device (`EndpointUrl`, `Name`) in SQLite. |
| `PUT` | `/api/devices/{id}` | Updates a managed device's name or endpoint URL in SQLite. |
| `DELETE` | `/api/devices/{id}` | Deletes a managed device and its stored history from SQLite. |
| `POST` | `/api/devices/discover` | Discovers virtual smart devices across localhost ports and optionally the local LAN subnet (`IncludeSubnetScan: true`), saving new devices to SQLite. |
| `GET` | `/api/devices/{idOrName}/info` | Polls live `/info` telemetry from the device, persists the snapshot to SQLite, and returns fresh metrics. |
| `GET` | `/api/devices/{idOrName}/config` | Returns supported remote commands advertised by the device's `/config`. |
| `GET` | `/api/devices/{idOrName}/telemetry` | Retrieves historical telemetry snapshots persisted in SQLite (`?limit=50`). |
| `GET` | `/api/devices/{idOrName}/commands` | Retrieves command execution audit logs persisted in SQLite (`?limit=50`). |
| `POST` | `/api/devices/{idOrName}/execute` | Executes a named action (`INFO`, `Start Calculator`, `Get Motion`, etc.) and logs the result in SQLite. |
| `POST` | `/api/devices/{idOrName}/command` | Executes a custom command (`FileName`, `Arguments`) on the device and logs it in SQLite. |
| `POST` | `/api/devices/{idOrName}/restart` | Sends `POST /restart` to the device and logs the command in SQLite. |
| `POST` | `/api/devices/{idOrName}/shutdown` | Sends `POST /shutdown` to the device and logs the command in SQLite. |
| `GET` / `POST` / `DELETE` | `/api/workflows` | Full CRUD + `PATCH /api/workflows/{id}/toggle` and `POST /api/workflows/{id}/trigger` backed by SQLite. |
| `GET` | `/api/dashboard/summary` | JSON summary of total/online/offline devices, telemetry, and active workflows. |
| `GET` | `/mcp/tools` | Lists all available MCP tools and their input JSON schemas. |
| `POST` | `/mcp` | Model Context Protocol (MCP) JSON-RPC 2.0 HTTP endpoint. |

---

## Automated Testing, CI/CD & Documentation

### Running Unit & Integration Tests
Execute the xUnit test suite (`23` tests covering Device API telemetry, Dashboard state & monitoring, Workflow Engine triggers/conditions/actions, and MCP JSON-RPC 2.0 server):
```bash
dotnet test HomeManagement.Tests/HomeManagement.Tests.csproj
```

### Continuous Integration & Security Pipelines (`.github/workflows/`)
1. **[`ci.yml`](.github/workflows/ci.yml) — Code Linter, Build, Tests & Security Audit**:
   - **Code Linter**: Validates code formatting and style rules via `dotnet format` and `.editorconfig` + Roslyn static analyzers.
   - **Automated Tests**: Runs the xUnit test suite with `XPlat Code Coverage` and uploads TRX/coverage artifacts.
   - **Security Scan**: Audits transitive NuGet dependencies (`dotnet list package --vulnerable --include-transitive`) and scans the repository for vulnerabilities, secrets, and misconfigurations using **Aqua Trivy**.
2. **[`docs-pages.yml`](.github/workflows/docs-pages.yml) — Automated Code Documentation to GitHub Pages**:
   - Compiles the solution with XML documentation comments enabled and runs [`scripts/generate-docs.ps1`](scripts/generate-docs.ps1) to build a searchable static HTML API & Architecture Reference Portal (`_site/index.html`), automatically publishing it to **GitHub Pages** on every push to `main`.

---

## Security & License

- Please review [SECURITY.md](SECURITY.md) for security considerations regarding remote command execution and local network deployment.
- Licensed under the [MIT License](LICENSE).
