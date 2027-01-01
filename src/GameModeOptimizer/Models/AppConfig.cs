using System.Collections.Generic;

namespace GameModeOptimizer.Models;

public sealed class AppConfig
{
    public int SchemaVersion { get; set; } = 1;
    public int GracePeriodSeconds { get; set; } = 8;
    public int ScannerDurationSeconds { get; set; } = 15;
    public double DownloadThresholdKbps { get; set; } = 200.0;
    public int DownloadBannerTimeoutSeconds { get; set; } = 10;
    public bool StartWithWindows { get; set; }
    public bool StartMinimizedToTray { get; set; } = true;
    public bool AutoRestoreOnCrashRecovery { get; set; } = true;
    public List<ManagedAppEntry> ManagedApps { get; set; } = new();
    public List<GameEntry> Games { get; set; } = new();
}
