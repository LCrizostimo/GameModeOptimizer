using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using GameModeOptimizer.Core;
using GameModeOptimizer.Models;

namespace GameModeOptimizer.Services.Optimization;

/// <summary>
/// Controla o encerramento seguro de aplicativos aprovados pelo usuário:
/// - Agrupa processos multi-instância (ex: Chrome, Edge, Discord) por aplicativo.
/// - Tenta fechamento gracioso (WM_CLOSE / CloseMainWindow) com timeout antes de forçar.
/// - Nunca toca em processos da Safelist, no jogo atual nem no Launcher Pai do jogo.
/// - Detecta apps Electron/Squirrel (Update.exe) e Store/UWP (AUMID) para reabertura fiel.
/// </summary>
public sealed class ProcessController
{
    private const uint TH32CS_SNAPPROCESS = 0x00000002;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const int ERROR_SUCCESS = 0;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetApplicationUserModelId(IntPtr hProcess, ref uint applicationUserModelIdLength, StringBuilder applicationUserModelId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    /// <summary>
    /// Descobre a cadeia de processos pais (ex: Steam, Riot, Epic, EA App) de um jogo em execução
    /// para proteger automaticamente o Launcher Pai contra encerramento.
    /// </summary>
    public HashSet<string> GetProtectedAncestorNames(int? triggerGamePid, string? triggerGameProcessName, string? associatedLauncher)
    {
        var protectedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(triggerGameProcessName))
            protectedNames.Add(Safelist.NormalizeName(triggerGameProcessName));

        if (!string.IsNullOrWhiteSpace(associatedLauncher))
            protectedNames.Add(Safelist.NormalizeName(associatedLauncher));

        if (!triggerGamePid.HasValue)
            return protectedNames;

        var parentMap = BuildProcessParentMap();
        var currentPid = (uint)triggerGamePid.Value;
        var visited = new HashSet<uint>();

        // Sobe até 6 níveis na árvore de processos (Jogo -> Bootstrapper -> Launcher -> Explorer)
        for (int depth = 0; depth < 6 && parentMap.TryGetValue(currentPid, out var info); depth++)
        {
            if (!visited.Add(currentPid))
                break;

            var name = Safelist.NormalizeName(info.ExeName);
            if (!string.IsNullOrWhiteSpace(name))
                protectedNames.Add(name);

            if (name.Equals("explorer", StringComparison.OrdinalIgnoreCase) || info.ParentPid == 0)
                break;

            currentPid = info.ParentPid;
        }

        return protectedNames;
    }

    public List<ClosedProcessRecord> CloseApprovedApps(
        IEnumerable<ManagedAppEntry> managedApps,
        GameProfileType profile,
        bool closeDiscordForThisGame,
        HashSet<string> protectedAncestors,
        HashSet<string>? skipProcessNames,
        bool isDryRun,
        Action<string> log)
    {
        var closedRecords = new List<ClosedProcessRecord>();
        var approved = managedApps.Where(a => a.IsApprovedToClose).ToList();
        if (approved.Count == 0)
        {
            log("Nenhum aplicativo aprovado para fechamento em config.json.");
            return closedRecords;
        }

        var runningByName = Process.GetProcesses()
            .GroupBy(p => Safelist.NormalizeName(p.ProcessName), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (var app in approved)
            {
                var normalized = Safelist.NormalizeName(app.ProcessName);
                if (string.IsNullOrWhiteSpace(normalized))
                    continue;

                if (Safelist.IsProtected(normalized) || Safelist.IsProtectedByPath(app.ExecutablePath))
                    continue;

                if (protectedAncestors.Contains(normalized))
                {
                    log($"Proteção de Launcher Pai: '{app.DisplayName}' mantido aberto.");
                    continue;
                }

                if (skipProcessNames is not null && skipProcessNames.Contains(normalized))
                {
                    log($"Download ativo protegido: '{app.DisplayName}' mantido aberto.");
                    continue;
                }

                // Regra de comunicação (Discord): no perfil Competitivo fica aberto por padrão;
                // no AAA/Extremo só fecha se explicitamente autorizado para o jogo/perfil.
                if (AppTagsClassifier.IsDiscord(normalized) && !closeDiscordForThisGame)
                {
                    log($"Comunicação preservada: '{app.DisplayName}' mantido aberto.");
                    continue;
                }

                // No perfil Competitivo (Foco em Rede), prioriza apps consumidores de rede
                if (profile == GameProfileType.Competitive && !app.IsNetworkConsumer && !app.IsDownloadCapable)
                    continue;

                if (!runningByName.TryGetValue(normalized, out var instances) || instances.Count == 0)
                    continue;

                var ramMb = instances.Sum(SafeGetWorkingSetMb);
                var resolvedExe = ResolveExecutablePath(instances, app.ExecutablePath);
                var (relaunchExe, relaunchArgs) = ResolveSquirrelRelaunch(resolvedExe, app.RelaunchExecutablePath, app.RelaunchArguments);
                var aumid = app.AppUserModelId ?? TryGetAumid(instances);

                if (isDryRun)
                {
                    log($"[SIMULAÇÃO] Fecharia '{app.DisplayName}' ({instances.Count} proc., ~{ramMb:F0} MB RAM) — reabrir depois: {(app.RelaunchAfterGame ? "Sim" : "Não")}.");
                    closedRecords.Add(new ClosedProcessRecord
                    {
                        DisplayName = app.DisplayName,
                        ProcessName = normalized,
                        ExecutablePath = resolvedExe,
                        RelaunchExecutablePath = relaunchExe,
                        RelaunchArguments = relaunchArgs,
                        AppUserModelId = aumid,
                        ShouldRelaunch = app.RelaunchAfterGame,
                        RamFreedMb = Math.Round(ramMb, 1),
                        ClosedAtUtc = DateTime.UtcNow
                    });
                    continue;
                }

                var closedOk = CloseProcessGroupGracefully(instances, app.ForceKillIfUnresponsive);
                if (closedOk)
                {
                    closedRecords.Add(new ClosedProcessRecord
                    {
                        DisplayName = app.DisplayName,
                        ProcessName = normalized,
                        ExecutablePath = resolvedExe,
                        RelaunchExecutablePath = relaunchExe,
                        RelaunchArguments = relaunchArgs,
                        AppUserModelId = aumid,
                        ShouldRelaunch = app.RelaunchAfterGame,
                        RamFreedMb = Math.Round(ramMb, 1),
                        ClosedAtUtc = DateTime.UtcNow
                    });
                    log($"Encerrado '{app.DisplayName}' ({instances.Count} proc., ~{ramMb:F0} MB).");
                }
                else
                {
                    log($"Aviso: não foi possível encerrar totalmente '{app.DisplayName}'.");
                }
            }
        }
        finally
        {
            foreach (var list in runningByName.Values)
            {
                foreach (var p in list)
                    p.Dispose();
            }
        }

        return closedRecords;
    }

    private static bool CloseProcessGroupGracefully(List<Process> instances, bool forceKillIfUnresponsive)
    {
        // 1. Tenta fechamento gracioso via WM_CLOSE em todas as janelas principais do grupo
        foreach (var p in instances)
        {
            try
            {
                if (!p.HasExited && p.MainWindowHandle != IntPtr.Zero)
                    p.CloseMainWindow();
            }
            catch
            {
                // Ignora processo que já fechou ou sem permissão
            }
        }

        // 2. Aguarda até 2.5s para o app salvar estado (evita corromper torrents / sessões de navegador)
        var deadline = DateTime.UtcNow.AddMilliseconds(2500);
        while (DateTime.UtcNow < deadline)
        {
            if (instances.All(SafeHasExited))
                return true;

            Thread.Sleep(150);
        }

        if (!forceKillIfUnresponsive)
            return instances.All(SafeHasExited);

        // 3. Fallback para apps que minimizam para a bandeja ao receber WM_CLOSE
        foreach (var p in instances)
        {
            try
            {
                if (!p.HasExited)
                    p.Kill(entireProcessTree: true);
            }
            catch
            {
                // Processo pode ter encerrado entre a verificação e o Kill
            }
        }

        Thread.Sleep(250);
        return instances.All(SafeHasExited);
    }

    private static (string? Exe, string? Args) ResolveSquirrelRelaunch(string exePath, string? configuredExe, string? configuredArgs)
    {
        if (!string.IsNullOrWhiteSpace(configuredExe))
            return (configuredExe, configuredArgs);

        if (string.IsNullOrWhiteSpace(exePath))
            return (null, null);

        try
        {
            var dir = Path.GetDirectoryName(exePath);
            var folderName = Path.GetFileName(dir);
            if (!string.IsNullOrWhiteSpace(dir)
                && !string.IsNullOrWhiteSpace(folderName)
                && folderName.StartsWith("app-", StringComparison.OrdinalIgnoreCase))
            {
                var parentDir = Directory.GetParent(dir)?.FullName;
                if (!string.IsNullOrWhiteSpace(parentDir))
                {
                    var updateExe = Path.Combine(parentDir, "Update.exe");
                    if (File.Exists(updateExe))
                    {
                        var fileName = Path.GetFileName(exePath);
                        return (updateExe, $"--processStart {fileName}");
                    }
                }
            }
        }
        catch
        {
            // Mantém caminho direto se falhar inspeção
        }

        return (null, null);
    }

    private static string? TryGetAumid(List<Process> instances)
    {
        foreach (var p in instances)
        {
            IntPtr handle = IntPtr.Zero;
            try
            {
                handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)p.Id);
                if (handle == IntPtr.Zero)
                    continue;

                uint length = 260;
                var sb = new StringBuilder((int)length);
                if (GetApplicationUserModelId(handle, ref length, sb) == ERROR_SUCCESS && sb.Length > 0)
                    return sb.ToString();
            }
            catch
            {
                // Ignora processo sem AUMID
            }
            finally
            {
                if (handle != IntPtr.Zero)
                    CloseHandle(handle);
            }
        }

        return null;
    }

    private static string ResolveExecutablePath(List<Process> instances, string fallbackPath)
    {
        foreach (var p in instances)
        {
            try
            {
                var path = p.MainModule?.FileName;
                if (!string.IsNullOrWhiteSpace(path))
                    return path;
            }
            catch
            {
                // Continua tentando outras instâncias
            }
        }

        return fallbackPath;
    }

    private static double SafeGetWorkingSetMb(Process p)
    {
        try
        {
            return p.WorkingSet64 / (1024.0 * 1024.0);
        }
        catch
        {
            return 0;
        }
    }

    private static bool SafeHasExited(Process p)
    {
        try
        {
            return p.HasExited;
        }
        catch
        {
            return true;
        }
    }

    private static Dictionary<uint, (uint ParentPid, string ExeName)> BuildProcessParentMap()
    {
        var map = new Dictionary<uint, (uint, string)>();
        var snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1))
            return map;

        try
        {
            var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            if (!Process32FirstW(snapshot, ref entry))
                return map;

            do
            {
                map[entry.th32ProcessID] = (entry.th32ParentProcessID, entry.szExeFile);
            }
            while (Process32NextW(snapshot, ref entry));
        }
        finally
        {
            CloseHandle(snapshot);
        }

        return map;
    }
}
