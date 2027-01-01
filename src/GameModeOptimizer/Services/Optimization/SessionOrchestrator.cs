using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GameModeOptimizer.Core;
using GameModeOptimizer.Models;

namespace GameModeOptimizer.Services.Optimization;

/// <summary>
/// Orquestra a ativação do Modo Game, o Modo Simulação (Dry-Run), a telemetria Antes vs. Depois,
/// a restauração completa ao sair e a recuperação automática em caso de crash / queda de luz.
/// </summary>
public sealed class SessionOrchestrator
{
    private static readonly string[] NetworkServices = { "DoSvc", "BITS" };
    private static readonly string[] MaintenanceServices = { "WSearch", "Spooler" };

    private readonly ConfigStore _configStore;
    private readonly WindowsServiceManager _serviceManager;
    private readonly PowerPlanManager _powerPlanManager;
    private readonly MemoryCleaner _memoryCleaner;
    private readonly DnsHelper _dnsHelper;
    private readonly ProcessController _processController;
    private readonly ShellLauncher _shellLauncher;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SessionLog? CurrentSession { get; private set; }
    public bool IsActive => CurrentSession is { IsActive: true, IsDryRun: false };

    public event Action<string>? LogEmitted;
    public event Action<SessionLog>? SessionUpdated;

    public SessionOrchestrator(ConfigStore configStore)
    {
        _configStore = configStore;
        _serviceManager = new WindowsServiceManager();
        _powerPlanManager = new PowerPlanManager();
        _memoryCleaner = new MemoryCleaner();
        _dnsHelper = new DnsHelper();
        _processController = new ProcessController();
        _shellLauncher = new ShellLauncher();
    }

    public async Task<SessionLog> ActivateAsync(
        AppConfig config,
        GameProfileType profile,
        bool isDryRun,
        GameEntry? triggerGame = null,
        int? triggerGamePid = null,
        HashSet<string>? skipProcessNames = null)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run(() => ActivateCore(config, profile, isDryRun, triggerGame, triggerGamePid, skipProcessNames))
                .ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SessionLog?> RestoreAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run(() => RestoreCore(CurrentSession ?? _configStore.LoadSessionLog()))
                .ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SessionLog?> RecoverIfNeededAsync()
    {
        var saved = _configStore.LoadSessionLog();
        if (saved is not { IsActive: true, IsDryRun: false })
            return null;

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                AppendLog(saved, "Recuperação de falhas iniciada (sessão anterior não havia sido encerrada).");
                return RestoreCore(saved);
            }).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private SessionLog ActivateCore(
        AppConfig config,
        GameProfileType profile,
        bool isDryRun,
        GameEntry? triggerGame,
        int? triggerGamePid,
        HashSet<string>? skipProcessNames)
    {
        if (IsActive && !isDryRun)
        {
            AppendLog(CurrentSession!, "Modo Game já está ativo — ativação duplicada ignorada.");
            return CurrentSession!;
        }

        var ramBefore = _memoryCleaner.GetAvailablePhysicalMemoryMb();
        var session = new SessionLog
        {
            IsActive = !isDryRun,
            IsDryRun = isDryRun,
            StartedAtUtc = DateTime.UtcNow,
            TriggerGameName = triggerGame?.Name ?? "Ativação Manual",
            TriggerGameExe = triggerGame?.ExecutablePath,
            Profile = profile,
            Telemetry = new SessionTelemetry
            {
                RamBeforeAvailableMb = Math.Round(ramBefore, 1)
            }
        };

        void Log(string msg) => AppendLog(session, msg);

        Log(isDryRun
            ? $"=== Iniciando SIMULAÇÃO (Dry-Run) | Perfil: {FormatProfile(profile)} ==="
            : $"=== Ativando Modo Game | Perfil: {FormatProfile(profile)} | Alvo: {session.TriggerGameName} ===");

        var applyNetwork = profile is GameProfileType.Competitive or GameProfileType.Extreme;
        var applyHardware = profile is GameProfileType.AaaImmersion or GameProfileType.Extreme;

        // 1. Serviços do Windows
        var servicesToPause = new List<string>();
        if (applyNetwork) servicesToPause.AddRange(NetworkServices);
        if (applyHardware) servicesToPause.AddRange(MaintenanceServices);

        if (servicesToPause.Count > 0)
        {
            var paused = _serviceManager.PauseServices(servicesToPause, isDryRun, Log);
            session.PausedServices.AddRange(paused);
            session.Telemetry.ServicesPausedCount = paused.Count;
            PersistIfReal(session);
        }

        // 2. Plano de Energia (AAA / Extremo)
        if (applyHardware)
        {
            var prevPower = _powerPlanManager.ActivateHighPerformance(isDryRun, Log);
            session.PreviousPowerPlanGuid = prevPower.ActiveSchemeGuid;
            session.PreviousPowerModeOverlayGuid = prevPower.ActiveOverlayGuid;
            PersistIfReal(session);
        }

        // 3. Processos aprovados (com proteção do Launcher Pai e downloads ativos)
        var protectedAncestors = _processController.GetProtectedAncestorNames(
            triggerGamePid,
            triggerGame?.ProcessName,
            triggerGame?.AssociatedLauncherProcess);

        var closeDiscord = triggerGame?.CloseDiscord ?? false;
        var closed = _processController.CloseApprovedApps(
            config.ManagedApps,
            profile,
            closeDiscord,
            protectedAncestors,
            skipProcessNames,
            isDryRun,
            Log);

        session.ClosedProcesses.AddRange(closed);
        session.Telemetry.ProcessesClosedCount = closed.Count;
        PersistIfReal(session);

        // 4. Flush DNS (Competitivo / Extremo)
        if (applyNetwork)
        {
            session.Telemetry.DnsFlushed = _dnsHelper.FlushDns(isDryRun, Log);
        }

        // 5. Standby List (AAA / Extremo)
        if (applyHardware)
        {
            session.Telemetry.StandbyListCleared = _memoryCleaner.PurgeStandbyList(isDryRun, Log);
        }

        // 6. Telemetria Antes vs. Depois
        var ramAfter = _memoryCleaner.GetAvailablePhysicalMemoryMb();
        session.Telemetry.RamAfterAvailableMb = Math.Round(ramAfter, 1);

        var measuredGain = Math.Max(0, ramAfter - ramBefore);
        var processSum = closed.Sum(c => c.RamFreedMb);
        session.Telemetry.RamFreedMb = Math.Round(isDryRun ? processSum : Math.Max(measuredGain, processSum), 1);

        Log(isDryRun
            ? $"=== Simulação concluída: ~{session.Telemetry.RamFreedMb:F0} MB estimados, {closed.Count} app(s), {session.PausedServices.Count} serviço(s). Nenhuma alteração foi feita. ==="
            : $"=== Modo Game ATIVO: {session.Telemetry.RamFreedMb:F0} MB liberados, {closed.Count} app(s) fechados, {session.PausedServices.Count} serviço(s) pausados. ===");

        if (!isDryRun)
        {
            CurrentSession = session;
            _configStore.SaveSessionLog(session);
        }

        SessionUpdated?.Invoke(session);
        return session;
    }

    private SessionLog? RestoreCore(SessionLog? session)
    {
        if (session is null)
            return null;

        void Log(string msg) => AppendLog(session, msg);

        if (session.IsDryRun)
        {
            Log("A última sessão foi apenas uma simulação (Dry-Run) — nada precisava ser restaurado.");
            SessionUpdated?.Invoke(session);
            return session;
        }

        Log("=== Restaurando ambiente original do Windows ===");

        if (session.PausedServices.Count > 0)
        {
            _serviceManager.RestoreServices(session.PausedServices, Log);
        }

        if (!string.IsNullOrWhiteSpace(session.PreviousPowerPlanGuid)
            || !string.IsNullOrWhiteSpace(session.PreviousPowerModeOverlayGuid))
        {
            _powerPlanManager.RestoreState(
                session.PreviousPowerPlanGuid,
                session.PreviousPowerModeOverlayGuid,
                Log);
        }

        foreach (var proc in session.ClosedProcesses)
        {
            if (proc.ShouldRelaunch)
            {
                _shellLauncher.RelaunchRecord(proc, Log);
            }
        }

        session.IsActive = false;
        session.RestoredAtUtc = DateTime.UtcNow;
        Log("=== Restauração concluída com sucesso. ===");

        CurrentSession = session;
        _configStore.SaveSessionLog(session);
        SessionUpdated?.Invoke(session);
        return session;
    }

    private void PersistIfReal(SessionLog session)
    {
        if (!session.IsDryRun)
            _configStore.SaveSessionLog(session);
    }

    private void AppendLog(SessionLog session, string message)
    {
        var formatted = $"[{DateTime.Now:HH:mm:ss}] {message}";
        session.Events.Add(formatted);
        LogEmitted?.Invoke(formatted);
    }

    private static string FormatProfile(GameProfileType profile) => profile switch
    {
        GameProfileType.Competitive => "Competitivo (Rede)",
        GameProfileType.AaaImmersion => "AAA / Imersão (Hardware)",
        GameProfileType.Extreme => "Extremo (Híbrido)",
        _ => profile.ToString()
    };
}
