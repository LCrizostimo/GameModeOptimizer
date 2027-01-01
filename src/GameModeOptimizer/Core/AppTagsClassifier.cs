using System;
using System.Collections.Generic;

namespace GameModeOptimizer.Core;

/// <summary>
/// Classifica aplicativos conhecidos com etiquetas de segurança e indica se podem
/// realizar downloads ativos que merecem verificação antes do encerramento.
/// </summary>
public static class AppTagsClassifier
{
    public const string TagPeripherals = "[Periféricos / Hardware]";
    public const string TagUnsavedData = "[Risco de Dados Não Salvos]";
    public const string TagCommsOverlay = "[Comunicação / Overlay]";

    private static readonly HashSet<string> PeripheralProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "lghub", "lghub_agent", "lghub_system_tray",
        "Razer Synapse 3", "RazerCentralService", "RzSynapse",
        "iCUE", "Corsair.Service",
        "ArmouryCrate", "ArmouryCrate.Service", "AsusAuraSync",
        "NGENUITY", "SteelSeriesGG", "SteelSeriesGGClient",
        "MSI.CentralServer", "Dragon Center", "FanControl",
        "MSIAfterburner", "RTSS", "HWInfo64", "CPUID"
    };

    private static readonly HashSet<string> UnsavedDataProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Code", "devenv", "rider64", "idea64", "pycharm64", "webstorm64",
        "notepad++", "sublime_text", "Obsidian", "Notion",
        "WINWORD", "EXCEL", "POWERPNT", "ONENOTE",
        "Photoshop", "Illustrator", "Adobe Premiere Pro", "AfterFX",
        "Resolve", "blender", "gimp-2.10", "audacity", "obs64", "Streamlabs OBS",
        "FL64", "Ableton Live", "Vegas"
    };

    private static readonly HashSet<string> CommsOverlayProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Discord", "DiscordCanary", "DiscordPTB",
        "ts3client_win64", "Teams", "ms-teams", "Slack",
        "Medal", "MedalEncoder", "Overwolf", "CurseForge",
        "Outplayed", "ShareX"
    };

    private static readonly HashSet<string> DownloadCapableProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "brave", "opera", "opera_gx", "vivaldi",
        "qbittorrent", "uTorrent", "BitTorrent", "Transmission", "Deluge",
        "Hydra", "hydra-launcher",
        "steam", "EpicGamesLauncher", "GalaxyClient", "Battle.net",
        "EADesktop", "Origin", "upc", "UbisoftConnect", "RiotClientServices",
        "XboxPcApp", "OneDrive", "Dropbox", "GoogleDriveFS", "MEGAsync",
        "IDMan", "jdownloader2", "Plex Media Server"
    };

    public static List<string> GetSafetyTags(string processName)
    {
        var name = Safelist.NormalizeName(processName);
        var tags = new List<string>();

        if (PeripheralProcesses.Contains(name))
            tags.Add(TagPeripherals);

        if (UnsavedDataProcesses.Contains(name))
            tags.Add(TagUnsavedData);

        if (CommsOverlayProcesses.Contains(name))
            tags.Add(TagCommsOverlay);

        return tags;
    }

    public static bool IsDownloadCapable(string processName)
    {
        var name = Safelist.NormalizeName(processName);
        return DownloadCapableProcesses.Contains(name);
    }

    public static bool IsDiscord(string processName)
    {
        var name = Safelist.NormalizeName(processName);
        return name.Equals("Discord", StringComparison.OrdinalIgnoreCase)
            || name.Equals("DiscordCanary", StringComparison.OrdinalIgnoreCase)
            || name.Equals("DiscordPTB", StringComparison.OrdinalIgnoreCase);
    }
}
