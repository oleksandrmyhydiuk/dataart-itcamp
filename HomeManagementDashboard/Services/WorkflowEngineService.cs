using System.Globalization;
using HomeManagement.Shared;
using HomeManagementDashboard.Data;
using HomeManagementDashboard.Models;
using Microsoft.EntityFrameworkCore;

namespace HomeManagementDashboard.Services;

public class WorkflowEngineService : IDisposable
{
    private readonly IDbContextFactory<HomeManagementDbContext> _dbFactory;
    private readonly DeviceMonitorService _monitor;
    private readonly List<WorkflowRule> _rules = new();
    private readonly List<WorkflowExecutionLog> _history = new();
    private readonly Lock _syncLock = new();

    public event Action? OnWorkflowStateChanged;

    public WorkflowEngineService(
        IDbContextFactory<HomeManagementDbContext> dbFactory,
        DeviceMonitorService monitor)
    {
        _dbFactory = dbFactory;
        _monitor = monitor;
        InitializeFromDatabase();
        _monitor.OnDevicePolledAsync += HandleDevicePolledAsync;
    }

    private void InitializeFromDatabase()
    {
        using var db = _dbFactory.CreateDbContext();
        db.Database.EnsureCreated();

        var existingRules = db.WorkflowRules
            .AsNoTracking()
            .OrderBy(r => r.CreatedAtUtc)
            .ToList();

        if (existingRules.Count == 0)
        {
            var seeded = CreateDefaultScenarios();
            foreach (var rule in seeded)
            {
                db.WorkflowRules.Add(MapToEntity(rule));
            }
            db.SaveChanges();

            lock (_syncLock)
            {
                _rules.AddRange(seeded);
            }
        }
        else
        {
            lock (_syncLock)
            {
                _rules.AddRange(existingRules.Select(MapFromEntity));
            }
        }

        var recentHistory = db.WorkflowExecutions
            .AsNoTracking()
            .OrderByDescending(e => e.TimestampUtc)
            .Take(40)
            .ToList();

        lock (_syncLock)
        {
            foreach (var h in recentHistory)
            {
                _history.Add(new WorkflowExecutionLog(
                    h.TimestampUtc.ToLocalTime(),
                    h.RuleId,
                    h.RuleName,
                    h.TriggerReason,
                    h.ActionSummary,
                    h.ResultOutput,
                    h.IsError));
            }
        }
    }

    private static List<WorkflowRule> CreateDefaultScenarios() =>
    [
        new WorkflowRule
        {
            Id = "wf-temp-guard",
            Name = "Контроль перегріву Device1",
            Description = "Автоматично запрашиває діагностику (INFO), якщо температура Device1 перевищує 44.0 °C",
            IsEnabled = true,
            TriggerType = WorkflowTriggerType.TelemetryUpdate,
            TriggerDeviceFilter = "Device1",
            CooldownSeconds = 30,
            Condition = new WorkflowCondition
            {
                Field = WorkflowMetricField.TemperatureCelsius,
                Operator = ComparisonOperator.GreaterThan,
                TargetValue = "44.0"
            },
            Action = new WorkflowActionDefinition
            {
                ActionType = WorkflowActionType.ExecuteDeviceAction,
                TargetDeviceNameOrUrl = "Device1",
                CommandOrActionName = "INFO"
            }
        },
        new WorkflowRule
        {
            Id = "wf-motion-check",
            Name = "Перевірка датчика руху (Get Motion)",
            Description = "Виконує команду 'Get Motion' на Device1, коли Uptime пристрою перевищує 60 секунд",
            IsEnabled = true,
            TriggerType = WorkflowTriggerType.TelemetryUpdate,
            TriggerDeviceFilter = "Device1",
            CooldownSeconds = 60,
            Condition = new WorkflowCondition
            {
                Field = WorkflowMetricField.UptimeSeconds,
                Operator = ComparisonOperator.GreaterThan,
                TargetValue = "60"
            },
            Action = new WorkflowActionDefinition
            {
                ActionType = WorkflowActionType.ExecuteDeviceAction,
                TargetDeviceNameOrUrl = "Device1",
                CommandOrActionName = "Get Motion"
            }
        },
        new WorkflowRule
        {
            Id = "wf-co2-ventilation",
            Name = "Контроль якості повітря (CO₂ > 520 ppm)",
            Description = "Генерує сповіщення про необхідність провітрювання, коли датчик CO₂ перевищує 520 ppm",
            IsEnabled = true,
            TriggerType = WorkflowTriggerType.TelemetryUpdate,
            TriggerDeviceFilter = "*",
            CooldownSeconds = 45,
            Condition = new WorkflowCondition
            {
                Field = WorkflowMetricField.Co2Ppm,
                Operator = ComparisonOperator.GreaterThan,
                TargetValue = "520"
            },
            Action = new WorkflowActionDefinition
            {
                ActionType = WorkflowActionType.DashboardNotification,
                TargetDeviceNameOrUrl = "*",
                CommandOrActionName = "VentilationAlert",
                NotificationMessage = "🍃 Рівень CO₂ перевищив 520 ppm — рекомендовано увімкнути вентиляцію."
            }
        },
        new WorkflowRule
        {
            Id = "wf-offline-alert",
            Name = "Сповіщення про втрату зв'язку з пристроєм",
            Description = "Генерує системне сповіщення у панелі, якщо будь-який пристрій переходить у стан Offline",
            IsEnabled = true,
            TriggerType = WorkflowTriggerType.DeviceBecameOffline,
            TriggerDeviceFilter = "*",
            CooldownSeconds = 15,
            Condition = new WorkflowCondition
            {
                Field = WorkflowMetricField.IsOnline,
                Operator = ComparisonOperator.Equals,
                TargetValue = "false"
            },
            Action = new WorkflowActionDefinition
            {
                ActionType = WorkflowActionType.DashboardNotification,
                TargetDeviceNameOrUrl = "*",
                CommandOrActionName = "Alert",
                NotificationMessage = "Увага! Зафіксовано перехід пристрою в стан OFFLINE."
            }
        }
    ];

    private static WorkflowRuleEntity MapToEntity(WorkflowRule rule) => new()
    {
        Id = rule.Id,
        Name = rule.Name,
        Description = rule.Description,
        IsEnabled = rule.IsEnabled,
        TriggerType = (int)rule.TriggerType,
        TriggerDeviceFilter = rule.TriggerDeviceFilter,
        ConditionField = (int)rule.Condition.Field,
        ConditionOperator = (int)rule.Condition.Operator,
        ConditionTargetValue = rule.Condition.TargetValue,
        ActionType = (int)rule.Action.ActionType,
        ActionTargetDevice = rule.Action.TargetDeviceNameOrUrl,
        ActionCommand = rule.Action.CommandOrActionName,
        NotificationMessage = rule.Action.NotificationMessage,
        CooldownSeconds = rule.CooldownSeconds,
        ExecutionCount = rule.ExecutionCount,
        LastTriggeredUtc = rule.LastTriggeredLocal?.ToUniversalTime(),
        LastExecutionResult = rule.LastExecutionResult,
        LastExecutionError = rule.LastExecutionError,
        CreatedAtUtc = DateTime.UtcNow
    };

    private static WorkflowRule MapFromEntity(WorkflowRuleEntity entity) => new()
    {
        Id = entity.Id,
        Name = entity.Name,
        Description = entity.Description,
        IsEnabled = entity.IsEnabled,
        TriggerType = (WorkflowTriggerType)entity.TriggerType,
        TriggerDeviceFilter = entity.TriggerDeviceFilter,
        Condition = new WorkflowCondition
        {
            Field = (WorkflowMetricField)entity.ConditionField,
            Operator = (ComparisonOperator)entity.ConditionOperator,
            TargetValue = entity.ConditionTargetValue
        },
        Action = new WorkflowActionDefinition
        {
            ActionType = (WorkflowActionType)entity.ActionType,
            TargetDeviceNameOrUrl = entity.ActionTargetDevice,
            CommandOrActionName = entity.ActionCommand,
            NotificationMessage = entity.NotificationMessage
        },
        CooldownSeconds = entity.CooldownSeconds,
        ExecutionCount = entity.ExecutionCount,
        LastTriggeredLocal = entity.LastTriggeredUtc?.ToLocalTime(),
        LastExecutionResult = entity.LastExecutionResult,
        LastExecutionError = entity.LastExecutionError
    };

    public IReadOnlyList<WorkflowRule> GetRules()
    {
        lock (_syncLock) return _rules.ToList();
    }

    public IReadOnlyList<WorkflowExecutionLog> GetExecutionHistory()
    {
        lock (_syncLock) return _history.ToList();
    }

    public WorkflowRule AddRule(WorkflowRule rule)
    {
        lock (_syncLock)
        {
            if (string.IsNullOrWhiteSpace(rule.Id))
            {
                rule.Id = Guid.NewGuid().ToString("N")[..8];
            }
            _rules.Add(rule);
        }

        using (var db = _dbFactory.CreateDbContext())
        {
            db.WorkflowRules.Add(MapToEntity(rule));
            db.SaveChanges();
        }

        _monitor.AddExternalLog("WorkflowEngine", "Scenario Created", $"Створено сценарій '{rule.Name}' ({rule.Condition.Describe()} → {rule.Action.Describe()})");
        NotifyChanged();
        return rule;
    }

    public bool RemoveRule(string id)
    {
        bool removed;
        lock (_syncLock)
        {
            var rule = _rules.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));
            removed = rule is not null && _rules.Remove(rule);
        }

        if (removed)
        {
            using var db = _dbFactory.CreateDbContext();
            var entity = db.WorkflowRules.FirstOrDefault(r => r.Id == id);
            if (entity is not null)
            {
                db.WorkflowRules.Remove(entity);
                db.SaveChanges();
            }
            NotifyChanged();
        }
        return removed;
    }

    public bool ToggleRule(string id)
    {
        bool? newState = null;
        lock (_syncLock)
        {
            var rule = _rules.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));
            if (rule is not null)
            {
                rule.IsEnabled = !rule.IsEnabled;
                newState = rule.IsEnabled;
            }
        }

        if (newState.HasValue)
        {
            using var db = _dbFactory.CreateDbContext();
            var entity = db.WorkflowRules.FirstOrDefault(r => r.Id == id);
            if (entity is not null)
            {
                entity.IsEnabled = newState.Value;
                db.SaveChanges();
            }
            NotifyChanged();
            return true;
        }
        return false;
    }

    private async Task HandleDevicePolledAsync(MonitoredDeviceState device, bool statusChanged, bool becameOnline)
    {
        List<WorkflowRule> activeRules;
        lock (_syncLock)
        {
            activeRules = _rules.Where(r => r.IsEnabled).ToList();
        }

        foreach (var rule in activeRules)
        {
            if (!MatchesDeviceFilter(rule.TriggerDeviceFilter, device))
                continue;

            bool triggerMatched = rule.TriggerType switch
            {
                WorkflowTriggerType.TelemetryUpdate => device.IsOnline,
                WorkflowTriggerType.DeviceBecameOnline => statusChanged && becameOnline && device.IsOnline,
                WorkflowTriggerType.DeviceBecameOffline => statusChanged && !device.IsOnline,
                WorkflowTriggerType.ManualOnly => false,
                _ => false
            };

            if (!triggerMatched) continue;

            if (rule.LastTriggeredLocal.HasValue &&
                (DateTime.Now - rule.LastTriggeredLocal.Value).TotalSeconds < Math.Max(1, rule.CooldownSeconds))
            {
                continue;
            }

            if (!EvaluateCondition(rule.Condition, device))
                continue;

            await ExecuteRuleActionAsync(rule, device, $"Авто-тригер: {device.EffectiveName} ({rule.Condition.Describe()})");
        }
    }

    public async Task<(bool Success, string Output)> TriggerRuleManuallyAsync(string idOrName)
    {
        WorkflowRule? rule;
        lock (_syncLock)
        {
            rule = _rules.FirstOrDefault(r =>
                string.Equals(r.Id, idOrName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(r.Name, idOrName, StringComparison.OrdinalIgnoreCase) ||
                r.Name.Contains(idOrName, StringComparison.OrdinalIgnoreCase));
        }

        if (rule is null)
        {
            return (false, $"Сценарій '{idOrName}' не знайдено.");
        }

        var contextDevice = _monitor.FindDevice(rule.Action.TargetDeviceNameOrUrl)
                            ?? _monitor.FindDevice(rule.TriggerDeviceFilter)
                            ?? _monitor.GetDevices().FirstOrDefault();

        var result = await ExecuteRuleActionAsync(rule, contextDevice, "Ручний / AI запуск");
        return (!rule.LastExecutionError, result);
    }

    private async Task<string> ExecuteRuleActionAsync(WorkflowRule rule, MonitoredDeviceState? contextDevice, string triggerReason)
    {
        string output;
        bool isError = false;

        try
        {
            if (rule.Action.ActionType == WorkflowActionType.DashboardNotification)
            {
                var msg = !string.IsNullOrWhiteSpace(rule.Action.NotificationMessage)
                    ? rule.Action.NotificationMessage!
                    : $"Спрацював сценарій '{rule.Name}' ({triggerReason})";
                output = msg;
                _monitor.AddExternalLog("WorkflowEngine", $"Alert [{rule.Name}]", msg);
            }
            else
            {
                var targetSpec = rule.Action.TargetDeviceNameOrUrl == "*" && contextDevice is not null
                    ? contextDevice.EffectiveName
                    : rule.Action.TargetDeviceNameOrUrl;

                var targetDevice = _monitor.FindDevice(targetSpec) ?? contextDevice;
                if (targetDevice is null)
                {
                    output = $"Цільовий пристрій '{targetSpec}' не знайдено.";
                    isError = true;
                }
                else if (!targetDevice.IsOnline)
                {
                    output = $"Цільовий пристрій '{targetDevice.EffectiveName}' зараз OFFLINE.";
                    isError = true;
                }
                else
                {
                    var cmdName = rule.Action.CommandOrActionName.Trim();
                    var matchedAction = targetDevice.Actions.FirstOrDefault(a =>
                        string.Equals(a.Action, cmdName, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(a.Command, cmdName, StringComparison.OrdinalIgnoreCase));

                    matchedAction ??= new DeviceAction(
                        cmdName,
                        cmdName.Equals("info", StringComparison.OrdinalIgnoreCase) ? CommandType.Get : CommandType.Post,
                        cmdName.ToLowerInvariant());

                    output = await _monitor.ExecuteActionAsync(targetDevice, matchedAction);
                    isError = targetDevice.LastActionIsError;
                }
            }
        }
        catch (Exception ex)
        {
            output = $"Помилка сценарію: {ex.Message}";
            isError = true;
        }

        var nowUtc = DateTime.UtcNow;
        lock (_syncLock)
        {
            rule.LastTriggeredLocal = nowUtc.ToLocalTime();
            rule.ExecutionCount++;
            rule.LastExecutionResult = output;
            rule.LastExecutionError = isError;

            _history.Insert(0, new WorkflowExecutionLog(
                nowUtc.ToLocalTime(),
                rule.Id,
                rule.Name,
                triggerReason,
                rule.Action.Describe(),
                output,
                isError));

            if (_history.Count > 40)
            {
                _history.RemoveAt(_history.Count - 1);
            }
        }

        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var entity = await db.WorkflowRules.FirstOrDefaultAsync(r => r.Id == rule.Id);
            if (entity is not null)
            {
                entity.ExecutionCount = rule.ExecutionCount;
                entity.LastTriggeredUtc = nowUtc;
                entity.LastExecutionResult = output;
                entity.LastExecutionError = isError;
            }

            db.WorkflowExecutions.Add(new WorkflowExecutionEntity
            {
                RuleId = rule.Id,
                RuleName = rule.Name,
                TriggerReason = triggerReason,
                ActionSummary = rule.Action.Describe(),
                ResultOutput = output,
                IsError = isError,
                TimestampUtc = nowUtc
            });

            await db.SaveChangesAsync();
        }
        catch
        {
            // Ignore transient DB write failures
        }

        NotifyChanged();
        return output;
    }

    private static bool MatchesDeviceFilter(string filter, MonitoredDeviceState device)
    {
        if (string.IsNullOrWhiteSpace(filter) || filter.Trim() == "*")
            return true;

        var f = filter.Trim();
        return string.Equals(device.EffectiveName, f, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(device.ReportedName, f, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(device.ConfiguredName, f, StringComparison.OrdinalIgnoreCase) ||
               device.EndpointUrl.Contains(f, StringComparison.OrdinalIgnoreCase);
    }

    private bool EvaluateCondition(WorkflowCondition condition, MonitoredDeviceState device)
    {
        if (condition.Field == WorkflowMetricField.IsOnline)
        {
            var targetBool = !string.Equals(condition.TargetValue?.Trim(), "false", StringComparison.OrdinalIgnoreCase) &&
                             condition.TargetValue?.Trim() != "0";
            return condition.Operator switch
            {
                ComparisonOperator.NotEquals => device.IsOnline != targetBool,
                _ => device.IsOnline == targetBool
            };
        }

        double actualValue = condition.Field switch
        {
            WorkflowMetricField.TemperatureCelsius => device.TemperatureCelsius,
            WorkflowMetricField.HumidityPercent => device.HumidityPercent,
            WorkflowMetricField.PowerWatts => device.PowerWatts,
            WorkflowMetricField.Co2Ppm => device.Co2Ppm,
            WorkflowMetricField.UptimeSeconds => device.UptimeSeconds,
            WorkflowMetricField.ResponseTimeMs => device.ResponseTimeMs,
            WorkflowMetricField.OnlineDevicesCount => _monitor.OnlineCount,
            _ => 0
        };

        if (!double.TryParse(condition.TargetValue, NumberStyles.Any, CultureInfo.InvariantCulture, out var threshold))
        {
            return false;
        }

        return condition.Operator switch
        {
            ComparisonOperator.GreaterThan => actualValue > threshold,
            ComparisonOperator.GreaterThanOrEqual => actualValue >= threshold,
            ComparisonOperator.LessThan => actualValue < threshold,
            ComparisonOperator.LessThanOrEqual => actualValue <= threshold,
            ComparisonOperator.Equals => Math.Abs(actualValue - threshold) < 0.001,
            ComparisonOperator.NotEquals => Math.Abs(actualValue - threshold) >= 0.001,
            _ => false
        };
    }

    private void NotifyChanged()
    {
        try
        {
            OnWorkflowStateChanged?.Invoke();
        }
        catch
        {
            // Ignore UI listener exceptions
        }
    }

    public void Dispose()
    {
        _monitor.OnDevicePolledAsync -= HandleDevicePolledAsync;
    }
}
