namespace GameModeOptimizer.Models;

public enum GameProfileType
{
    Competitive,
    AaaImmersion,
    Extreme
}

public enum DownloadPolicy
{
    AskOnScreen,
    PrioritizeGame,
    ProtectDownloads
}

public sealed class GameEntry
{
    public string Name { get; set; } = string.Empty;
    public string ExecutablePath { get; set; } = string.Empty;
    public string ProcessName { get; set; } = string.Empty;
    public GameProfileType Profile { get; set; } = GameProfileType.AaaImmersion;
    public DownloadPolicy DownloadPolicy { get; set; } = DownloadPolicy.AskOnScreen;
    public bool CloseDiscord { get; set; }
    public string? AssociatedLauncherProcess { get; set; }
}
