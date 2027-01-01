using System.Collections.Generic;

namespace GameModeOptimizer.Models;

public sealed class ManagedAppEntry
{
    public string DisplayName { get; set; } = string.Empty;
    public string ProcessName { get; set; } = string.Empty;
    public string ExecutablePath { get; set; } = string.Empty;
    public string? RelaunchExecutablePath { get; set; }
    public string? RelaunchArguments { get; set; }
    public string? AppUserModelId { get; set; }
    public bool IsApprovedToClose { get; set; }
    public bool RelaunchAfterGame { get; set; } = true;
    public bool ForceKillIfUnresponsive { get; set; } = true;
    public bool IsNetworkConsumer { get; set; }
    public bool IsDownloadCapable { get; set; }
    public List<string> Tags { get; set; } = new();
}
