using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GameModeOptimizer.Services.Optimization;

public sealed record PowerStateSnapshot(string? ActiveSchemeGuid, string? ActiveOverlayGuid);

/// <summary>
/// Gerencia o Plano de Energia (GUID clássico) e o Power Mode Overlay (Windows 10/11 Modern Standby),
/// sempre salvando os GUIDs exatos anteriores para restauração fiel.
/// </summary>
public sealed class PowerPlanManager
{
    private static readonly Guid HighPerformanceSchemeGuid = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    private static readonly Guid BestPerformanceOverlayGuid = new("ded574b5-45a0-4f42-8737-46345c09c238");

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern uint PowerGetEffectiveOverlayScheme(out Guid effectiveOverlayGuid);

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern uint PowerSetActiveOverlayScheme(Guid overlaySchemeGuid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    public PowerStateSnapshot CaptureCurrentState()
    {
        string? schemeGuid = null;
        if (PowerGetActiveScheme(IntPtr.Zero, out var ptr) == 0 && ptr != IntPtr.Zero)
        {
            try
            {
                schemeGuid = Marshal.PtrToStructure<Guid>(ptr).ToString("D");
            }
            finally
            {
                LocalFree(ptr);
            }
        }

        string? overlayGuid = null;
        try
        {
            if (PowerGetEffectiveOverlayScheme(out var overlay) == 0 && overlay != Guid.Empty)
            {
                overlayGuid = overlay.ToString("D");
            }
        }
        catch (EntryPointNotFoundException)
        {
            // Versões antigas do Windows 10 sem API de overlay
        }
        catch
        {
            // Ignora falha de leitura do overlay
        }

        return new PowerStateSnapshot(schemeGuid, overlayGuid);
    }

    public PowerStateSnapshot ActivateHighPerformance(bool isDryRun, Action<string> log)
    {
        var previous = CaptureCurrentState();
        var hasHighPerformancePlan = PlanExistsInPowerCfg(HighPerformanceSchemeGuid);

        if (isDryRun)
        {
            if (hasHighPerformancePlan)
                log($"[SIMULAÇÃO] Trocaria o plano de energia ({previous.ActiveSchemeGuid ?? "atual"}) para Alto Desempenho.");
            else
                log("[SIMULAÇÃO] Plano clássico 'Alto Desempenho' não existe (Modern Standby) — aplicaria Power Mode 'Melhor Desempenho'.");
            return previous;
        }

        if (hasHighPerformancePlan)
        {
            var target = HighPerformanceSchemeGuid;
            if (PowerSetActiveScheme(IntPtr.Zero, ref target) == 0)
            {
                log("Plano de energia alterado para Alto Desempenho.");
            }
            else
            {
                log("Aviso: não foi possível alterar o plano de energia via PowerSetActiveScheme.");
            }
        }
        else
        {
            log("Plano clássico 'Alto Desempenho' ausente (Modern Standby) — aplicando Power Mode Overlay 'Melhor Desempenho'.");
        }

        TrySetOverlay(BestPerformanceOverlayGuid, log, "Power Mode Overlay definido para Melhor Desempenho.");
        return previous;
    }

    public void RestoreState(string? previousSchemeGuid, string? previousOverlayGuid, Action<string> log)
    {
        if (!string.IsNullOrWhiteSpace(previousSchemeGuid) && Guid.TryParse(previousSchemeGuid, out var scheme))
        {
            if (PowerSetActiveScheme(IntPtr.Zero, ref scheme) == 0)
                log($"Plano de energia restaurado ({previousSchemeGuid}).");
            else
                log($"Aviso: falha ao restaurar plano de energia ({previousSchemeGuid}).");
        }

        if (!string.IsNullOrWhiteSpace(previousOverlayGuid) && Guid.TryParse(previousOverlayGuid, out var overlay))
        {
            TrySetOverlay(overlay, log, $"Power Mode Overlay restaurado ({previousOverlayGuid}).");
        }
    }

    private static void TrySetOverlay(Guid overlayGuid, Action<string> log, string successMessage)
    {
        try
        {
            if (PowerSetActiveOverlayScheme(overlayGuid) == 0)
            {
                log(successMessage);
            }
        }
        catch (EntryPointNotFoundException)
        {
            // Não suportado nesta build do Windows
        }
        catch
        {
            // Ignora erro não-crítico de overlay
        }
    }

    private static bool PlanExistsInPowerCfg(Guid schemeGuid)
    {
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "powercfg.exe",
                    Arguments = "/list",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true
                }
            };

            process.Start();
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(3000);
            return output.Contains(schemeGuid.ToString("D"), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}
