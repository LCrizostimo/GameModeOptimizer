using System;
using System.Collections.Generic;
using System.IO;

namespace GameModeOptimizer.Core;

/// <summary>
/// Lista interna imutável de processos críticos do Windows, drivers, serviços essenciais
/// e Anti-Cheats. Nenhum processo listado aqui pode ser sugerido ou encerrado.
/// </summary>
public static class Safelist
{
    private static readonly HashSet<string> ProtectedProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        // Núcleo e subsistemas críticos do Windows
        "System",
        "Idle",
        "Registry",
        "Memory Compression",
        "smss",
        "csrss",
        "wininit",
        "services",
        "lsass",
        "lsaiso",
        "winlogon",
        "svchost",
        "fontdrvhost",
        "dwm",
        "explorer",
        "taskhostw",
        "sihost",
        "ctfmon",
        "conhost",
        "dllhost",
        "RuntimeBroker",
        "ShellExperienceHost",
        "StartMenuExperienceHost",
        "SearchHost",
        "TextInputHost",
        "ApplicationFrameHost",
        "LockApp",
        "WmiPrvSE",
        "spoolsv",
        "audiodg",
        "WUDFHost",
        "dashost",
        "SecurityHealthService",
        "SecurityHealthSystray",
        "MsMpEng",
        "NisSrv",
        "smartscreen",
        "TiWorker",
        "TrustedInstaller",
        "SgrmBroker",
        "AggregatorHost",
        "CompPkgSrv",
        "Widgets",
        "SystemSettings",
        "msiexec",

        // Drivers e utilitários críticos de GPU / Áudio / Chipset
        "NVDisplay.Container",
        "nvcontainer",
        "NVIDIA Share",
        "nvwmi64",
        "RadeonSoftware",
        "AMDRSServ",
        "AMDRSSrcExt",
        "amdfendrsr",
        "atieclxx",
        "atiesrxx",
        "igfxEM",
        "igfxCUIService",
        "IntelCpHDCPSvc",
        "RtkAudUService64",
        "RtkNGUI64",
        "NahimicService",

        // Sistemas Anti-Cheat (blindagem total)
        "vgk",
        "vgc",
        "vgtray",
        "EasyAntiCheat",
        "EasyAntiCheat_EOS",
        "EasyAntiCheat_Setup",
        "BEService",
        "BEDaisy",
        "BattlEye",
        "PnkBstrA",
        "PnkBstrB",
        "FaceIt",
        "faceitclient",
        "faceitservice",
        "XIGNCODE3",
        "xxd-0",
        "GameGuard",
        "GameMon",
        "GameMon64",
        "mhyprot2",
        "mhyprot3",
        "HoYoKProtect",
        "Randgrid",
        "EAAntiCheat.GameService",
        "EAAntiCheat.GameServiceLauncher",
        "Denuvo",
        "SGuard64",
        "SGuardSvc64",

        // Auto-proteção
        "GameModeOptimizer"
    };

    public static bool IsProtected(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
            return true;

        var normalized = NormalizeName(processName);
        return ProtectedProcessNames.Contains(normalized);
    }

    public static bool IsProtectedByPath(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
            return false;

        var fileName = Path.GetFileNameWithoutExtension(executablePath);
        if (IsProtected(fileName))
            return true;

        // Protege executáveis dentro de System32\DriverStore ou System32\drivers
        var normalizedPath = executablePath.Replace('/', '\\');
        return normalizedPath.Contains(@"\Windows\System32\DriverStore\", StringComparison.OrdinalIgnoreCase)
            || normalizedPath.Contains(@"\Windows\System32\drivers\", StringComparison.OrdinalIgnoreCase);
    }

    public static string NormalizeName(string processName)
    {
        var trimmed = processName.Trim();
        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[..^4];
        return trimmed;
    }

    public static IReadOnlyCollection<string> GetAllProtectedNames() => ProtectedProcessNames;
}
