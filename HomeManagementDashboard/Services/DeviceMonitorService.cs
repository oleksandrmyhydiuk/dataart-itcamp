using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using HomeManagement.Shared;
using HomeManagementDashboard.Data;
using HomeManagementDashboard.Models;
using Microsoft.EntityFrameworkCore;

namespace HomeManagementDashboard.Services;

public class DeviceMonitorService : IHostedService, IDisposable
{
    private readonly IDbContextFactory<HomeManagementDbContext> _dbFactory;
    private readonly ILogger<DeviceMonitorService> _logger;
    private readonly HttpClient _httpClient;
    private readonly List<MonitoredDeviceState> _devices = new();
    private readonly List<ActivityLogEntry> _activityLogs = new();
    private readonly Lock _syncLock = new();
    private PeriodicTimer? _timer;
    private Task? _pollingTask;
    private CancellationTokenSource? _cts;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public bool AutoRefreshEnabled { get; set; } = true;
    public int RefreshIntervalSeconds { get; set; } = 3;
    public DateTime? LastGlobalRefresh { get; private set; }

    public event Action? OnStateChanged;
    public event Func<MonitoredDeviceState, bool, bool, Task>? OnDevicePolledAsync;

    public DeviceMonitorService(
        IDbContextFactory<HomeManagementDbContext> dbFactory,
        IConfiguration configuration,
        ILogger<DeviceMonitorService> logger)
    {
        _dbFactory = dbFactory;
        _logger = logger;

        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
            AllowAutoRedirect = true
        };

        _httpClient = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(3.5)
        };

        InitializeFromDatabase(configuration);
    }

    private void InitializeFromDatabase(IConfiguration configuration)
    {
        using var db = _dbFactory.CreateDbContext();
        db.Database.EnsureCreated();

        var existingDevices = db.Devices
            .AsNoTracking()
            .OrderBy(d => d.CreatedAtUtc)
            .ToList();

        if (existingDevices.Count == 0)
        {
            var configured = configuration.GetSection("MonitoredDevices").Get<List<DeviceEndpointConfig>>() ?? new();
            if (configured.Count == 0)
            {
                configured.Add(new DeviceEndpointConfig { Name = "Device1", Url = "http://localhost:1235" });
                configured.Add(new DeviceEndpointConfig { Name = "Device2", Url = "http://localhost:1237" });
            }

            foreach (var item in configured)
            {
                var normalized = NormalizeUrl(item.Url);
                var entity = new DeviceEntity
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Name = string.IsNullOrWhiteSpace(item.Name) ? normalized : item.Name.Trim(),
                    EndpointUrl = normalized,
                    CreatedAtUtc = DateTime.UtcNow,
                    UpdatedAtUtc = DateTime.UtcNow
                };
                db.Devices.Add(entity);
                existingDevices.Add(entity);
            }

            db.SaveChanges();
        }

        lock (_syncLock)
        {
            foreach (var entity in existingDevices)
            {
                var state = MapEntityToState(entity);

                var recentTelemetry = db.TelemetryRecords
                    .AsNoTracking()
                    .Where(t => t.DeviceId == entity.Id && t.IsOnline)
                    .OrderByDescending(t => t.TimestampUtc)
                    .Take(24)
                    .ToList();
                recentTelemetry.Reverse();

                foreach (var sample in recentTelemetry)
                {
                    var localTime = sample.TimestampUtc.ToLocalTime();
                    state.TemperatureHistory.Add(new MetricSample(localTime, sample.TemperatureCelsius));
                    state.HumidityHistory.Add(new MetricSample(localTime, sample.HumidityPercent));
                    state.PowerHistory.Add(new MetricSample(localTime, sample.PowerWatts));
                    state.Co2History.Add(new MetricSample(localTime, sample.Co2Ppm));
                }

                _devices.Add(state);
            }
        }
    }

    private static MonitoredDeviceState MapEntityToState(DeviceEntity entity)
    {
        List<DeviceAction> actions;
        try
        {
            actions = JsonSerializer.Deserialize<List<DeviceAction>>(entity.ActionsJson, JsonOptions) ?? new();
        }
        catch
        {
            actions = new();
        }

        return new MonitoredDeviceState
        {
            Id = entity.Id,
            EndpointUrl = entity.EndpointUrl,
            ConfiguredName = entity.Name,
            ReportedName = entity.ReportedName,
            ReportedAddress = entity.ReportedAddress,
            IsOnline = entity.IsOnline,
            ResponseTimeMs = entity.ResponseTimeMs,
            TemperatureCelsius = entity.TemperatureCelsius,
            HumidityPercent = entity.HumidityPercent,
            PowerWatts = entity.PowerWatts,
            Co2Ppm = entity.Co2Ppm,
            UptimeSeconds = entity.UptimeSeconds,
            LastOnlineLocal = entity.LastOnlineUtc?.ToLocalTime(),
            Actions = actions
        };
    }

    public IReadOnlyList<MonitoredDeviceState> GetDevices()
    {
        lock (_syncLock)
        {
            return _devices.ToList();
        }
    }

    public IReadOnlyList<ActivityLogEntry> GetActivityLogs()
    {
        lock (_syncLock)
        {
            return _activityLogs.ToList();
        }
    }

    public int TotalCount
    {
        get { lock (_syncLock) return _devices.Count; }
    }

    public int OnlineCount
    {
        get { lock (_syncLock) return _devices.Count(d => d.IsOnline); }
    }

    public int OfflineCount
    {
        get { lock (_syncLock) return _devices.Count(d => !d.IsOnline); }
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _timer = new PeriodicTimer(TimeSpan.FromSeconds(RefreshIntervalSeconds));
        _pollingTask = RunPollingLoopAsync(_cts.Token);
        return Task.CompletedTask;
    }

    private async Task RunPollingLoopAsync(CancellationToken token)
    {
        try
        {
            await RefreshAllAsync(token);

            while (_timer is not null && await _timer.WaitForNextTickAsync(token))
            {
                if (AutoRefreshEnabled)
                {
                    await RefreshAllAsync(token);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in device polling loop");
        }
    }

    public async Task RefreshAllAsync(CancellationToken token = default)
    {
        List<MonitoredDeviceState> snapshot;
        lock (_syncLock)
        {
            snapshot = _devices.ToList();
        }

        await Task.WhenAll(snapshot.Select(d => PollDeviceAsync(d, token)));
        LastGlobalRefresh = DateTime.Now;
        NotifyStateChanged();
    }

    public async Task PollDeviceAsync(MonitoredDeviceState device, CancellationToken token = default)
    {
        var wasOnline = device.IsOnline;
        var hadBeenChecked = device.HasEverBeenChecked;
        device.IsChecking = true;
        NotifyStateChanged();

        var sw = Stopwatch.StartNew();
        try
        {
            var baseUrl = device.EndpointUrl.TrimEnd('/');
            using var infoResponse = await _httpClient.GetAsync($"{baseUrl}/info", token);
            infoResponse.EnsureSuccessStatusCode();

            var info = await infoResponse.Content.ReadFromJsonAsync<DeviceInfo>(JsonOptions, token);
            sw.Stop();

            if (info is null)
            {
                throw new InvalidOperationException("Empty response from /info endpoint.");
            }

            try
            {
                using var configResponse = await _httpClient.GetAsync($"{baseUrl}/config", token);
                if (configResponse.IsSuccessStatusCode)
                {
                    var config = await configResponse.Content.ReadFromJsonAsync<DeviceConfig>(JsonOptions, token);
                    if (config?.Actions is not null)
                    {
                        device.Actions = config.Actions.ToList();
                    }
                }
            }
            catch
            {
                // Keep previous actions if /config fails transiently
            }

            lock (_syncLock)
            {
                device.ReportedName = info.Name;
                device.ReportedAddress = info.Address;
                device.RawMetrics = info.Metrics ?? new Dictionary<string, string>();
                device.ResponseTimeMs = sw.ElapsedMilliseconds;
                device.IsOnline = true;
                device.ErrorMessage = null;
                device.LastCheckedLocal = DateTime.Now;
                device.LastOnlineLocal = DateTime.Now;
                device.HasEverBeenChecked = true;

                if (device.RawMetrics.TryGetValue("UptimeSeconds", out var uptimeStr) &&
                    int.TryParse(uptimeStr, NumberStyles.Any, CultureInfo.InvariantCulture, out var uptime))
                {
                    device.UptimeSeconds = uptime;
                }

                if (device.RawMetrics.TryGetValue("Temperature", out var tempStr) &&
                    double.TryParse(tempStr, NumberStyles.Any, CultureInfo.InvariantCulture, out var temp))
                {
                    device.TemperatureCelsius = Math.Round(temp, 1);
                    AppendSample(device.TemperatureHistory, device.TemperatureCelsius);
                }

                if (device.RawMetrics.TryGetValue("Humidity", out var humStr) &&
                    double.TryParse(humStr, NumberStyles.Any, CultureInfo.InvariantCulture, out var hum))
                {
                    device.HumidityPercent = Math.Round(hum, 1);
                    AppendSample(device.HumidityHistory, device.HumidityPercent);
                }

                if (device.RawMetrics.TryGetValue("PowerWatts", out var pwrStr) &&
                    double.TryParse(pwrStr, NumberStyles.Any, CultureInfo.InvariantCulture, out var pwr))
                {
                    device.PowerWatts = Math.Round(pwr, 1);
                    AppendSample(device.PowerHistory, device.PowerWatts);
                }

                if (device.RawMetrics.TryGetValue("Co2Ppm", out var co2Str) &&
                    int.TryParse(co2Str, NumberStyles.Any, CultureInfo.InvariantCulture, out var co2))
                {
                    device.Co2Ppm = co2;
                    AppendSample(device.Co2History, device.Co2Ppm);
                }

                if (!wasOnline)
                {
                    AddLogInternal(device.EffectiveName, "Status", $"Пристрій в мережі (ONLINE) — {device.EndpointUrl} ({device.ResponseTimeMs} мс)");
                }
            }

            await PersistTelemetryAsync(device, token);

            if (OnDevicePolledAsync is not null)
            {
                await OnDevicePolledAsync.Invoke(device, !wasOnline || !hadBeenChecked, !wasOnline);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
        {
            sw.Stop();
            var statusChanged = wasOnline || !hadBeenChecked;
            lock (_syncLock)
            {
                device.IsOnline = false;
                device.ResponseTimeMs = 0;
                device.LastCheckedLocal = DateTime.Now;
                device.ErrorMessage = ex is TaskCanceledException
                    ? "Таймаут з'єднання (пристрій не відповідає)"
                    : "Не вдалося підключитися до пристрою";

                if (statusChanged)
                {
                    AddLogInternal(device.EffectiveName, "Status", $"Пристрій недоступний (OFFLINE) — {device.EndpointUrl}", isError: true);
                }
                device.HasEverBeenChecked = true;
            }

            await PersistTelemetryAsync(device, token);

            if (OnDevicePolledAsync is not null)
            {
                await OnDevicePolledAsync.Invoke(device, statusChanged, false);
            }
        }
        finally
        {
            device.IsChecking = false;
            NotifyStateChanged();
        }
    }

    private async Task PersistTelemetryAsync(MonitoredDeviceState device, CancellationToken token)
    {
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(token);
            var entity = await db.Devices.FirstOrDefaultAsync(d => d.Id == device.Id, token);
            if (entity is null) return;

            entity.ReportedName = device.ReportedName;
            entity.ReportedAddress = device.ReportedAddress;
            entity.IsOnline = device.IsOnline;
            entity.ResponseTimeMs = device.ResponseTimeMs;
            entity.TemperatureCelsius = device.TemperatureCelsius;
            entity.HumidityPercent = device.HumidityPercent;
            entity.PowerWatts = device.PowerWatts;
            entity.Co2Ppm = device.Co2Ppm;
            entity.UptimeSeconds = device.UptimeSeconds;
            entity.ActionsJson = JsonSerializer.Serialize(device.Actions, JsonOptions);
            entity.UpdatedAtUtc = DateTime.UtcNow;
            if (device.IsOnline)
            {
                entity.LastOnlineUtc = DateTime.UtcNow;
            }

            db.TelemetryRecords.Add(new TelemetryRecordEntity
            {
                DeviceId = device.Id,
                TimestampUtc = DateTime.UtcNow,
                IsOnline = device.IsOnline,
                ResponseTimeMs = device.ResponseTimeMs,
                TemperatureCelsius = device.TemperatureCelsius,
                HumidityPercent = device.HumidityPercent,
                PowerWatts = device.PowerWatts,
                Co2Ppm = device.Co2Ppm,
                UptimeSeconds = device.UptimeSeconds
            });

            await db.SaveChangesAsync(token);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to persist telemetry for device {DeviceId}", device.Id);
        }
    }

    public async Task<string> ExecuteActionAsync(MonitoredDeviceState device, DeviceAction action)
    {
        var baseUrl = device.EndpointUrl.TrimEnd('/');
        var targetUrl = $"{baseUrl}/{action.Command.TrimStart('/')}";
        var methodStr = action.CommandType.ToString().ToUpperInvariant();

        try
        {
            HttpResponseMessage response;
            if (action.CommandType == CommandType.Get)
            {
                response = await _httpClient.GetAsync(targetUrl);
            }
            else
            {
                var content = !string.IsNullOrWhiteSpace(action.CommandArgs)
                    ? new StringContent(action.CommandArgs, Encoding.UTF8, "application/json")
                    : new StringContent(string.Empty, Encoding.UTF8, "application/json");
                response = await _httpClient.PostAsync(targetUrl, content);
            }

            var body = await response.Content.ReadAsStringAsync();
            var output = string.IsNullOrWhiteSpace(body)
                ? $"Виконано успішно (HTTP {(int)response.StatusCode})"
                : body.Trim();

            var isSuccess = response.IsSuccessStatusCode;

            lock (_syncLock)
            {
                device.LastActionName = action.Action;
                device.LastActionOutput = output;
                device.LastActionTime = DateTime.Now;
                device.LastActionIsError = !isSuccess;
                AddLogInternal(device.EffectiveName, $"Action [{action.Action}]", output, !isSuccess);
            }

            await PersistCommandLogAsync(device.Id, action.Action, methodStr, targetUrl, action.CommandArgs, output, isSuccess);
            NotifyStateChanged();
            return output;
        }
        catch (Exception ex)
        {
            var errMsg = $"Помилка виконання '{action.Action}': {ex.Message}";
            lock (_syncLock)
            {
                device.LastActionName = action.Action;
                device.LastActionOutput = errMsg;
                device.LastActionTime = DateTime.Now;
                device.LastActionIsError = true;
                AddLogInternal(device.EffectiveName, $"Action [{action.Action}]", errMsg, isError: true);
            }

            await PersistCommandLogAsync(device.Id, action.Action, methodStr, targetUrl, action.CommandArgs, errMsg, false);
            NotifyStateChanged();
            return errMsg;
        }
    }

    private async Task PersistCommandLogAsync(
        string deviceId,
        string actionName,
        string httpMethod,
        string endpoint,
        string? requestPayload,
        string responseOutput,
        bool isSuccess)
    {
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            if (!await db.Devices.AnyAsync(d => d.Id == deviceId)) return;

            db.CommandLogs.Add(new CommandLogEntity
            {
                DeviceId = deviceId,
                ActionName = actionName,
                HttpMethod = httpMethod,
                Endpoint = endpoint,
                RequestPayload = requestPayload,
                ResponseOutput = responseOutput,
                IsSuccess = isSuccess,
                ExecutedAtUtc = DateTime.UtcNow
            });

            await db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to persist command log for device {DeviceId}", deviceId);
        }
    }

    public async Task<MonitoredDeviceState?> AddDeviceAndReturnAsync(string url, string? customName = null)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;

        var normalized = NormalizeUrl(url);
        MonitoredDeviceState? added;

        lock (_syncLock)
        {
            if (_devices.Any(d => string.Equals(d.EndpointUrl.TrimEnd('/'), normalized, StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }

            added = new MonitoredDeviceState
            {
                Id = Guid.NewGuid().ToString("N"),
                EndpointUrl = normalized,
                ConfiguredName = string.IsNullOrWhiteSpace(customName) ? normalized : customName.Trim()
            };
            _devices.Add(added);
            AddLogInternal(added.EffectiveName, "System", $"Додано новий пристрій для моніторингу: {normalized}");
        }

        await using (var db = await _dbFactory.CreateDbContextAsync())
        {
            db.Devices.Add(new DeviceEntity
            {
                Id = added.Id,
                Name = added.ConfiguredName,
                EndpointUrl = added.EndpointUrl,
                CreatedAtUtc = DateTime.UtcNow,
                UpdatedAtUtc = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        await PollDeviceAsync(added);
        return added;
    }

    public async Task<bool> AddDeviceAsync(string url, string? customName = null)
    {
        return await AddDeviceAndReturnAsync(url, customName) is not null;
    }

    public async Task<MonitoredDeviceState?> UpdateDeviceAsync(string id, string? newName, string? newEndpointUrl)
    {
        MonitoredDeviceState? target;
        lock (_syncLock)
        {
            target = _devices.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));
            if (target is null) return null;

            if (!string.IsNullOrWhiteSpace(newName))
            {
                target.ConfiguredName = newName.Trim();
            }

            if (!string.IsNullOrWhiteSpace(newEndpointUrl))
            {
                target.EndpointUrl = NormalizeUrl(newEndpointUrl);
            }
        }

        await using (var db = await _dbFactory.CreateDbContextAsync())
        {
            var entity = await db.Devices.FirstOrDefaultAsync(d => d.Id == target.Id);
            if (entity is not null)
            {
                entity.Name = target.ConfiguredName;
                entity.EndpointUrl = target.EndpointUrl;
                entity.UpdatedAtUtc = DateTime.UtcNow;
                await db.SaveChangesAsync();
            }
        }

        await PollDeviceAsync(target);
        NotifyStateChanged();
        return target;
    }

    public void RemoveDevice(string id)
    {
        _ = RemoveDeviceAsync(id);
    }

    public async Task<bool> RemoveDeviceAsync(string id)
    {
        MonitoredDeviceState? target;
        lock (_syncLock)
        {
            target = _devices.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));
            if (target is null) return false;

            _devices.Remove(target);
            AddLogInternal(target.EffectiveName, "System", $"Пристрій видалено зі списку моніторингу ({target.EndpointUrl})");
        }

        await using (var db = await _dbFactory.CreateDbContextAsync())
        {
            var entity = await db.Devices.FirstOrDefaultAsync(d => d.Id == target.Id);
            if (entity is not null)
            {
                db.Devices.Remove(entity);
                await db.SaveChangesAsync();
            }
        }

        NotifyStateChanged();
        return true;
    }

    public async Task<List<MonitoredDeviceState>> DiscoverDevicesAsync(
        bool includeSubnetScan = false,
        int[]? ports = null,
        CancellationToken cancellationToken = default)
    {
        var discovered = new List<MonitoredDeviceState>();
        var candidateUrls = new List<string>();

        var localhostPorts = ports is { Length: > 0 }
            ? ports
            : new[] { 1234, 1235, 1236, 1237, 1238, 1239, 1240, 5000, 5001 };

        foreach (var port in localhostPorts)
        {
            candidateUrls.Add($"http://localhost:{port}");
        }

        if (includeSubnetScan)
        {
            var subnet = NetworkManager.GetLocalSubnet();
            if (!subnet.StartsWith("0.0.0.", StringComparison.Ordinal))
            {
                var lanPorts = ports is { Length: > 0 } ? ports : new[] { 1235, 1237, 5000 };
                for (int host = 1; host <= 254; host++)
                {
                    foreach (var port in lanPorts)
                    {
                        candidateUrls.Add($"http://{subnet}{host}:{port}");
                    }
                }
            }
        }

        using var semaphore = new SemaphoreSlim(32);
        var discoveredLock = new Lock();

        var tasks = candidateUrls.Select(async url =>
        {
            await semaphore.WaitAsync(cancellationToken);
            try
            {
                bool alreadyExists;
                lock (_syncLock)
                {
                    alreadyExists = _devices.Any(d =>
                        string.Equals(d.EndpointUrl.TrimEnd('/'), url, StringComparison.OrdinalIgnoreCase) ||
                        (url.EndsWith(":1234") && d.EndpointUrl.EndsWith(":1235")) ||
                        (url.EndsWith(":1236") && d.EndpointUrl.EndsWith(":1237")));
                }

                if (alreadyExists) return;

                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(includeSubnetScan ? TimeSpan.FromMilliseconds(350) : TimeSpan.FromMilliseconds(800));

                using var resp = await _httpClient.GetAsync($"{url}/info", cts.Token);
                if (!resp.IsSuccessStatusCode) return;

                var info = await resp.Content.ReadFromJsonAsync<DeviceInfo>(JsonOptions, cts.Token);
                if (info is null || string.IsNullOrWhiteSpace(info.Name)) return;

                var added = await AddDeviceAndReturnAsync(url, info.Name);
                if (added is not null)
                {
                    lock (discoveredLock)
                    {
                        discovered.Add(added);
                    }
                }
            }
            catch
            {
                // Host/port not running a compatible HomeManagement device
            }
            finally
            {
                semaphore.Release();
            }
        });

        await Task.WhenAll(tasks);
        return discovered;
    }

    public async Task<int> DiscoverLocalhostDevicesAsync()
    {
        var found = await DiscoverDevicesAsync(includeSubnetScan: false);
        return found.Count;
    }

    public async Task<List<TelemetryRecordEntity>> GetTelemetryHistoryAsync(string deviceId, int limit = 50)
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        return await db.TelemetryRecords
            .AsNoTracking()
            .Where(t => t.DeviceId == deviceId)
            .OrderByDescending(t => t.TimestampUtc)
            .Take(Math.Clamp(limit, 1, 500))
            .ToListAsync();
    }

    public async Task<List<CommandLogEntity>> GetCommandLogsAsync(string deviceId, int limit = 50)
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        return await db.CommandLogs
            .AsNoTracking()
            .Where(c => c.DeviceId == deviceId)
            .OrderByDescending(c => c.ExecutedAtUtc)
            .Take(Math.Clamp(limit, 1, 500))
            .ToListAsync();
    }

    public void ClearLogs()
    {
        lock (_syncLock)
        {
            _activityLogs.Clear();
        }
        NotifyStateChanged();
    }

    public void AddExternalLog(string deviceOrSource, string category, string message, bool isError = false)
    {
        lock (_syncLock)
        {
            AddLogInternal(deviceOrSource, category, message, isError);
        }
        NotifyStateChanged();
    }

    public MonitoredDeviceState? FindDevice(string nameOrUrl)
    {
        if (string.IsNullOrWhiteSpace(nameOrUrl)) return null;
        var q = nameOrUrl.Trim().TrimEnd('/');
        lock (_syncLock)
        {
            return _devices.FirstOrDefault(d =>
                string.Equals(d.Id, q, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(d.EffectiveName, q, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(d.ReportedName, q, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(d.ConfiguredName, q, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(d.EndpointUrl.TrimEnd('/'), q, StringComparison.OrdinalIgnoreCase) ||
                d.EffectiveName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                d.EndpointUrl.Contains(q, StringComparison.OrdinalIgnoreCase));
        }
    }

    private static string NormalizeUrl(string url)
    {
        var normalized = url.Trim().TrimEnd('/');
        if (!normalized.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !normalized.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            normalized = $"http://{normalized}";
        }
        return normalized;
    }

    private static void AppendSample(List<MetricSample> history, double value)
    {
        history.Add(new MetricSample(DateTime.Now, value));
        if (history.Count > 24)
        {
            history.RemoveAt(0);
        }
    }

    private void AddLogInternal(string deviceName, string category, string message, bool isError = false)
    {
        _activityLogs.Insert(0, new ActivityLogEntry(DateTime.Now, deviceName, category, message, isError));
        if (_activityLogs.Count > 50)
        {
            _activityLogs.RemoveAt(_activityLogs.Count - 1);
        }
    }

    private void NotifyStateChanged()
    {
        try
        {
            OnStateChanged?.Invoke();
        }
        catch
        {
            // Ignore UI subscriber exceptions
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_cts is not null)
        {
            await _cts.CancelAsync();
        }
        _timer?.Dispose();
        if (_pollingTask is not null)
        {
            await Task.WhenAny(_pollingTask, Task.Delay(1000, cancellationToken));
        }
    }

    public void Dispose()
    {
        _cts?.Dispose();
        _timer?.Dispose();
        _httpClient.Dispose();
    }
}
