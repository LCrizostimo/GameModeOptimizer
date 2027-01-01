using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using GameModeOptimizer.Core;
using GameModeOptimizer.Models;

namespace GameModeOptimizer.Services.SystemMetrics;

public sealed record ScanProgress(int ElapsedSeconds, int TotalSeconds, double Percent, string StatusText);

public sealed record SystemScanReport(
    List<ScanResultItem> Items,
    bool NetworkMetricsAvailable,
    string? WarningMessage);

/// <summary>
/// Scanner Inteligente do Sistema: coleta métricas reais durante uma janela de 10-15 segundos
/// (RAM, CPU, GPU/VRAM via Performance Counters com fallback seguro, e Rede via ETW),
/// agrupa por aplicativo, filtra pela Safelist e aplica etiquetas de impacto e segurança.
/// </summary>
public sealed partial class SystemScannerService
{
    public const string TagHighNetwork = "[Alto Impacto na Rede]";
    public const string TagHighRamVram = "[Alto Uso de RAM/VRAM]";
    public const string TagBackgroundGpu = "[Uso de GPU em Segundo Plano]";

    private readonly EtwNetworkMonitor _networkMonitor;

    [GeneratedRegex(@"pid_(\d+)_", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex GpuPidRegex();

    public SystemScannerService(EtwNetworkMonitor? networkMonitor = null)
    {
        _networkMonitor = networkMonitor ?? new EtwNetworkMonitor();
    }

    public async Task<SystemScanReport> ScanAsync(
        AppConfig existingConfig,
        int durationSeconds = 15,
        IProgress<ScanProgress>? progress = null,
        Action<string>? log = null,
        CancellationToken cancellationToken = default)
    {
        durationSeconds = Math.Clamp(durationSeconds, 5, 30);
        var duration = TimeSpan.FromSeconds(durationSeconds);

        progress?.Report(new ScanProgress(0, durationSeconds, 0, "Iniciando coleta de métricas (ETW + CPU/RAM/GPU)..."));

        // Inicia ETW de rede em paralelo para toda a janela de amostragem
        var networkTask = _networkMonitor.SampleNetworkKbpsAsync(duration, log, cancellationToken);

        var startCpuByPid = CaptureCpuBaseline();
        var pidToName = new Dictionary<int, string>();
        var pidToExe = new Dictionary<int, string>();
        var ramPeakByApp = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var instanceMaxByApp = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var displayNameByApp = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var exeByApp = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var gpuPeakByPid = new Dictionary<int, double>();
        var vramPeakByPid = new Dictionary<int, double>();

        var stopwatch = Stopwatch.StartNew();

        for (int sec = 1; sec <= durationSeconds; sec++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(1000, cancellationToken).ConfigureAwait(false);

            SampleProcessesSnapshot(pidToName, pidToExe, ramPeakByApp, instanceMaxByApp, displayNameByApp, exeByApp);

            // Coleta GPU/VRAM a cada 3 segundos (Performance Counters de GPU são mais pesados)
            if (sec == 1 || sec % 3 == 0 || sec == durationSeconds)
            {
                SampleGpuCountersSafe(gpuPeakByPid, vramPeakByPid);
            }

            var pct = (double)sec / durationSeconds * 100.0;
            progress?.Report(new ScanProgress(
                sec,
                durationSeconds,
                pct,
                $"Coletando métricas do sistema... ({sec}s / {durationSeconds}s)"));
        }

        stopwatch.Stop();
        var endCpuByPid = CaptureCpuBaseline();
        var networkSample = await networkTask.ConfigureAwait(false);

        // Calcula CPU % por PID e agrega tudo por aplicativo
        var cpuByApp = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var elapsedMs = Math.Max(500.0, stopwatch.Elapsed.TotalMilliseconds);
        var coreCount = Math.Max(1, Environment.ProcessorCount);

        foreach (var kvp in endCpuByPid)
        {
            if (!pidToName.TryGetValue(kvp.Key, out var appName))
                continue;

            var startCpu = startCpuByPid.GetValueOrDefault(kvp.Key, TimeSpan.Zero);
            var deltaMs = (kvp.Value - startCpu).TotalMilliseconds;
            if (deltaMs <= 0)
                continue;

            var cpuPct = (deltaMs / (elapsedMs * coreCount)) * 100.0;
            cpuByApp[appName] = cpuByApp.GetValueOrDefault(appName) + cpuPct;
        }

        // Agrega Rede, GPU e VRAM por aplicativo
        var netByApp = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var kvp in networkSample.KbpsByPid)
        {
            if (pidToName.TryGetValue(kvp.Key, out var appName))
                netByApp[appName] = netByApp.GetValueOrDefault(appName) + kvp.Value;
        }

        var gpuByApp = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var kvp in gpuPeakByPid)
        {
            if (pidToName.TryGetValue(kvp.Key, out var appName))
                gpuByApp[appName] = Math.Min(100.0, gpuByApp.GetValueOrDefault(appName) + kvp.Value);
        }

        var vramByApp = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var kvp in vramPeakByPid)
        {
            if (pidToName.TryGetValue(kvp.Key, out var appName))
                vramByApp[appName] = vramByApp.GetValueOrDefault(appName) + kvp.Value;
        }

        var savedMap = existingConfig.ManagedApps
            .GroupBy(a => Safelist.NormalizeName(a.ProcessName), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var items = new List<ScanResultItem>();
        foreach (var appName in ramPeakByApp.Keys)
        {
            var exePath = exeByApp.GetValueOrDefault(appName, string.Empty);
            if (Safelist.IsProtected(appName) || Safelist.IsProtectedByPath(exePath))
                continue;

            var ramMb = Math.Round(ramPeakByApp.GetValueOrDefault(appName), 1);
            var cpuPct = Math.Round(Math.Min(100.0, cpuByApp.GetValueOrDefault(appName)), 1);
            var gpuPct = Math.Round(gpuByApp.GetValueOrDefault(appName), 1);
            var vramMb = Math.Round(vramByApp.GetValueOrDefault(appName), 1);
            var netKbps = Math.Round(netByApp.GetValueOrDefault(appName), 1);

            // Ignora micro-processos inativos sem impacto relevante (exceto se já estiverem configurados)
            var hasSaved = savedMap.TryGetValue(appName, out var savedEntry);
            if (!hasSaved && ramMb < 15 && cpuPct < 0.5 && netKbps < 1 && gpuPct < 0.5)
                continue;

            var impactTags = new List<string>();
            if (netKbps >= 50.0)
                impactTags.Add(TagHighNetwork);
            if (ramMb >= 250.0 || vramMb >= 150.0)
                impactTags.Add(TagHighRamVram);
            if (gpuPct >= 2.0)
                impactTags.Add(TagBackgroundGpu);

            var safetyTags = AppTagsClassifier.GetSafetyTags(appName);

            items.Add(new ScanResultItem
            {
                DisplayName = displayNameByApp.GetValueOrDefault(appName, appName),
                ProcessName = appName,
                ExecutablePath = exePath,
                InstanceCount = instanceMaxByApp.GetValueOrDefault(appName, 1),
                RamMb = ramMb,
                CpuPercent = cpuPct,
                GpuPercent = gpuPct,
                VramMb = vramMb,
                NetworkKbps = netKbps,
                IsApprovedToClose = savedEntry?.IsApprovedToClose ?? false,
                RelaunchAfterGame = savedEntry?.RelaunchAfterGame ?? true,
                ImpactTags = impactTags,
                SafetyTags = safetyTags
            });
        }

        var ordered = items
            .OrderByDescending(i => i.ImpactTags.Count)
            .ThenByDescending(i => i.NetworkKbps)
            .ThenByDescending(i => i.RamMb)
            .ToList();

        progress?.Report(new ScanProgress(
            durationSeconds,
            durationSeconds,
            100,
            $"Varredura concluída: {ordered.Count} aplicativo(s) seguros encontrados."));

        return new SystemScanReport(ordered, networkSample.Succeeded, networkSample.WarningMessage);
    }

    private static Dictionary<int, TimeSpan> CaptureCpuBaseline()
    {
        var map = new Dictionary<int, TimeSpan>();
        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                map[proc.Id] = proc.TotalProcessorTime;
            }
            catch
            {
                // Ignora processos protegidos do sistema
            }
            finally
            {
                proc.Dispose();
            }
        }

        return map;
    }

    private static void SampleProcessesSnapshot(
        Dictionary<int, string> pidToName,
        Dictionary<int, string> pidToExe,
        Dictionary<string, double> ramPeakByApp,
        Dictionary<string, int> instanceMaxByApp,
        Dictionary<string, string> displayNameByApp,
        Dictionary<string, string> exeByApp)
    {
        var currentRamByApp = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var currentCountByApp = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                var name = Safelist.NormalizeName(proc.ProcessName);
                if (Safelist.IsProtected(name))
                    continue;

                pidToName[proc.Id] = name;
                currentCountByApp[name] = currentCountByApp.GetValueOrDefault(name) + 1;
                currentRamByApp[name] = currentRamByApp.GetValueOrDefault(name) + (proc.WorkingSet64 / (1024.0 * 1024.0));

                if (!exeByApp.ContainsKey(name))
                {
                    var exePath = TryGetMainModulePath(proc);
                    if (!string.IsNullOrWhiteSpace(exePath))
                    {
                        exeByApp[name] = exePath;
                        pidToExe[proc.Id] = exePath;

                        var friendly = TryGetFriendlyName(exePath, name);
                        displayNameByApp[name] = friendly;
                    }
                    else if (!displayNameByApp.ContainsKey(name))
                    {
                        displayNameByApp[name] = name;
                    }
                }
            }
            catch
            {
                // Processo encerrou ou sem permissão de leitura
            }
            finally
            {
                proc.Dispose();
            }
        }

        foreach (var kvp in currentRamByApp)
        {
            if (kvp.Value > ramPeakByApp.GetValueOrDefault(kvp.Key))
                ramPeakByApp[kvp.Key] = kvp.Value;
        }

        foreach (var kvp in currentCountByApp)
        {
            if (kvp.Value > instanceMaxByApp.GetValueOrDefault(kvp.Key))
                instanceMaxByApp[kvp.Key] = kvp.Value;
        }
    }

    private static void SampleGpuCountersSafe(
        Dictionary<int, double> gpuPeakByPid,
        Dictionary<int, double> vramPeakByPid)
    {
        try
        {
            if (PerformanceCounterCategory.Exists("GPU Process Memory"))
            {
                var category = new PerformanceCounterCategory("GPU Process Memory");
                var instances = category.GetInstanceNames();
                var vramSnapshot = new Dictionary<int, double>();

                foreach (var inst in instances)
                {
                    var match = GpuPidRegex().Match(inst);
                    if (!match.Success || !int.TryParse(match.Groups[1].Value, out var pid))
                        continue;

                    try
                    {
                        using var counter = new PerformanceCounter("GPU Process Memory", "Dedicated Usage", inst, readOnly: true);
                        var bytes = counter.NextValue();
                        vramSnapshot[pid] = vramSnapshot.GetValueOrDefault(pid) + (bytes / (1024.0 * 1024.0));
                    }
                    catch
                    {
                        // Instância encerrada durante leitura
                    }
                }

                foreach (var kvp in vramSnapshot)
                {
                    if (kvp.Value > vramPeakByPid.GetValueOrDefault(kvp.Key))
                        vramPeakByPid[kvp.Key] = kvp.Value;
                }
            }
        }
        catch
        {
            // Fallback silencioso caso contadores de VRAM não existam
        }

        try
        {
            if (PerformanceCounterCategory.Exists("GPU Engine"))
            {
                var category = new PerformanceCounterCategory("GPU Engine");
                var instances = category.GetInstanceNames();
                var gpuSnapshot = new Dictionary<int, double>();

                foreach (var inst in instances)
                {
                    if (!inst.Contains("engtype_3D", StringComparison.OrdinalIgnoreCase)
                        && !inst.Contains("engtype_VideoDecode", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var match = GpuPidRegex().Match(inst);
                    if (!match.Success || !int.TryParse(match.Groups[1].Value, out var pid))
                        continue;

                    try
                    {
                        using var counter = new PerformanceCounter("GPU Engine", "Utilization Percentage", inst, readOnly: true);
                        _ = counter.NextValue();
                        var val = counter.NextValue();
                        gpuSnapshot[pid] = gpuSnapshot.GetValueOrDefault(pid) + val;
                    }
                    catch
                    {
                        // Instância encerrada durante leitura
                    }
                }

                foreach (var kvp in gpuSnapshot)
                {
                    if (kvp.Value > gpuPeakByPid.GetValueOrDefault(kvp.Key))
                        gpuPeakByPid[kvp.Key] = kvp.Value;
                }
            }
        }
        catch
        {
            // Fallback silencioso caso contadores de GPU não existam
        }
    }

    private static string? TryGetMainModulePath(Process proc)
    {
        try
        {
            return proc.MainModule?.FileName;
        }
        catch
        {
            return null;
        }
    }

    private static string TryGetFriendlyName(string exePath, string fallback)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(exePath);
            if (!string.IsNullOrWhiteSpace(info.FileDescription))
                return info.FileDescription.Trim();
            if (!string.IsNullOrWhiteSpace(info.ProductName))
                return info.ProductName.Trim();
            return Path.GetFileNameWithoutExtension(exePath);
        }
        catch
        {
            return fallback;
        }
    }
}
