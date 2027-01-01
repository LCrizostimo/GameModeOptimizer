using System;
using System.Collections.Generic;

namespace GameModeOptimizer.Models;

public sealed class ClosedProcessRecord
{
    public string DisplayName { get; set; } = string.Empty;
    public string ProcessName { get; set; } = string.Empty;
    public string ExecutablePath { get; set; } = string.Empty;
    public string? RelaunchExecutablePath { get; set; }
    public string? RelaunchArguments { get; set; }
    public string? AppUserModelId { get; set; }
    public bool ShouldRelaunch { get; set; }
    public double RamFreedMb { get; set; }
    public DateTime ClosedAtUtc { get; set; } = DateTime.UtcNow;
}

public sealed class PausedServiceRecord
{
    public string ServiceName { get; set; } = string.Empty;
    public string PreviousStatus { get; set; } = string.Empty;
    public DateTime PausedAtUtc { get; set; } = DateTime.UtcNow;
}

public sealed class SessionTelemetry
{
    public double RamBeforeAvailableMb { get; set; }
    public double RamAfterAvailableMb { get; set; }
    public double RamFreedMb { get; set; }
    public int ProcessesClosedCount { get; set; }
    public int ServicesPausedCount { get; set; }
    public bool StandbyListCleared { get; set; }
    public bool DnsFlushed { get; set; }
}

public sealed class SessionLog
{
    public bool IsActive { get; set; }
    public bool IsDryRun { get; set; }
    public string SessionId { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime StartedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? RestoredAtUtc { get; set; }
    public string? TriggerGameName { get; set; }
    public string? TriggerGameExe { get; set; }
    public GameProfileType Profile { get; set; } = GameProfileType.AaaImmersion;
    public string? PreviousPowerPlanGuid { get; set; }
    public string? PreviousPowerModeOverlayGuid { get; set; }
    public List<ClosedProcessRecord> ClosedProcesses { get; set; } = new();
    public List<PausedServiceRecord> PausedServices { get; set; } = new();
    public List<string> Events { get; set; } = new();
    public SessionTelemetry Telemetry { get; set; } = new();
}
