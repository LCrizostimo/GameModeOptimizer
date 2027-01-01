using System.Collections.Generic;

namespace GameModeOptimizer.Models;

public sealed class ScanResultItem
{
    public string DisplayName { get; set; } = string.Empty;
    public string ProcessName { get; set; } = string.Empty;
    public string ExecutablePath { get; set; } = string.Empty;
    public int InstanceCount { get; set; } = 1;
    public double RamMb { get; set; }
    public double CpuPercent { get; set; }
    public double GpuPercent { get; set; }
    public double VramMb { get; set; }
    public double NetworkKbps { get; set; }
    public bool IsApprovedToClose { get; set; }
    public bool RelaunchAfterGame { get; set; } = true;
    public List<string> ImpactTags { get; set; } = new();
    public List<string> SafetyTags { get; set; } = new();
}
