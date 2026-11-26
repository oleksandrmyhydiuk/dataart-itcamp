using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace HomeManagementDashboard.Data;

/// <summary>
/// Persisted smart home device entity stored in the SQLite database.
/// </summary>
public class DeviceEntity
{
    [Key]
    [MaxLength(64)]
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    [Required]
    [MaxLength(128)]
    public string Name { get; set; } = string.Empty;

    [Required]
    [MaxLength(256)]
    public string EndpointUrl { get; set; } = string.Empty;

    [MaxLength(128)]
    public string? ReportedName { get; set; }

    [MaxLength(128)]
    public string? ReportedAddress { get; set; }

    public bool IsOnline { get; set; }
    public long ResponseTimeMs { get; set; }
    public double TemperatureCelsius { get; set; }
    public double HumidityPercent { get; set; }
    public double PowerWatts { get; set; }
    public int Co2Ppm { get; set; }
    public int UptimeSeconds { get; set; }

    public string ActionsJson { get; set; } = "[]";

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LastOnlineUtc { get; set; }

    public List<TelemetryRecordEntity> TelemetryRecords { get; set; } = new();
    public List<CommandLogEntity> CommandLogs { get; set; } = new();
}

/// <summary>
/// Historical telemetry snapshot recorded for a smart home device.
/// </summary>
public class TelemetryRecordEntity
{
    [Key]
    public long Id { get; set; }

    [Required]
    [MaxLength(64)]
    public string DeviceId { get; set; } = string.Empty;

    [ForeignKey(nameof(DeviceId))]
    public DeviceEntity? Device { get; set; }

    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public bool IsOnline { get; set; }
    public long ResponseTimeMs { get; set; }
    public double TemperatureCelsius { get; set; }
    public double HumidityPercent { get; set; }
    public double PowerWatts { get; set; }
    public int Co2Ppm { get; set; }
    public int UptimeSeconds { get; set; }
}

/// <summary>
/// Persisted audit record of a remote command executed on a smart home device.
/// </summary>
public class CommandLogEntity
{
    [Key]
    public long Id { get; set; }

    [Required]
    [MaxLength(64)]
    public string DeviceId { get; set; } = string.Empty;

    [ForeignKey(nameof(DeviceId))]
    public DeviceEntity? Device { get; set; }

    [Required]
    [MaxLength(128)]
    public string ActionName { get; set; } = string.Empty;

    [MaxLength(16)]
    public string HttpMethod { get; set; } = "POST";

    [MaxLength(256)]
    public string Endpoint { get; set; } = string.Empty;

    public string? RequestPayload { get; set; }
    public string ResponseOutput { get; set; } = string.Empty;
    public bool IsSuccess { get; set; }
    public DateTime ExecutedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Persisted smart home automation workflow rule (Trigger -> Condition -> Action).
/// </summary>
public class WorkflowRuleEntity
{
    [Key]
    [MaxLength(64)]
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];

    [Required]
    [MaxLength(128)]
    public string Name { get; set; } = string.Empty;

    [MaxLength(512)]
    public string Description { get; set; } = string.Empty;

    public bool IsEnabled { get; set; } = true;
    public int TriggerType { get; set; }

    [MaxLength(128)]
    public string TriggerDeviceFilter { get; set; } = "*";

    public int ConditionField { get; set; }
    public int ConditionOperator { get; set; }

    [MaxLength(64)]
    public string ConditionTargetValue { get; set; } = string.Empty;

    public int ActionType { get; set; }

    [MaxLength(128)]
    public string ActionTargetDevice { get; set; } = "Device1";

    [MaxLength(256)]
    public string ActionCommand { get; set; } = "INFO";

    [MaxLength(512)]
    public string? NotificationMessage { get; set; }

    public int CooldownSeconds { get; set; } = 30;
    public int ExecutionCount { get; set; }
    public DateTime? LastTriggeredUtc { get; set; }
    public string? LastExecutionResult { get; set; }
    public bool LastExecutionError { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Persisted execution log entry for a triggered workflow rule.
/// </summary>
public class WorkflowExecutionEntity
{
    [Key]
    public long Id { get; set; }

    [Required]
    [MaxLength(64)]
    public string RuleId { get; set; } = string.Empty;

    [MaxLength(128)]
    public string RuleName { get; set; } = string.Empty;

    [MaxLength(256)]
    public string TriggerReason { get; set; } = string.Empty;

    [MaxLength(256)]
    public string ActionSummary { get; set; } = string.Empty;

    public string ResultOutput { get; set; } = string.Empty;
    public bool IsError { get; set; }
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
}
