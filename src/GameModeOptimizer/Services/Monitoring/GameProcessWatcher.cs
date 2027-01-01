using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Threading;
using System.Threading.Tasks;
using GameModeOptimizer.Core;
using GameModeOptimizer.Models;

namespace GameModeOptimizer.Services.Monitoring;

public sealed record RunningWindowCandidate(string WindowTitle, string ProcessName, string ExecutablePath);

/// <summary>
/// Monitora abertura e fechamento de jogos cadastrados via eventos nativos WMI
/// (Win32_ProcessStartTrace / Win32_ProcessStopTrace) consumindo ~0% de CPU em repouso.
/// Implementa Grace Period configurável (padrão 8s) e respeita a pausa temporária da bandeja.
/// </summary>
public sealed class GameProcessWatcher : IDisposable
{
    private readonly object _sync = new();
    private ManagementEventWatcher? _startWatcher;
    private ManagementEventWatcher? _stopWatcher;
    private Dictionary<string, GameEntry> _gamesByProcess = new(StringComparer.OrdinalIgnoreCase);
    private GameEntry? _activeGame;
    private int? _activeGamePid;
    private CancellationTokenSource? _gracePeriodCts;
    private int _gracePeriodSeconds = 8;
    private bool _isPaused;
    private bool _disposed;

    public event Action<GameEntry, int>? GameDetected;
    public event Action<GameEntry>? GameExitedAfterGracePeriod;
    public event Action<string>? LogEmitted;

    public bool IsPaused
    {
        get { lock (_sync) return _isPaused; }
        set { lock (_sync) _isPaused = value; }
    }

    public void UpdateConfiguration(IReadOnlyList<GameEntry> games, int gracePeriodSeconds)
    {
        lock (_sync)
        {
            _gracePeriodSeconds = Math.Clamp(gracePeriodSeconds, 0, 60);
            _gamesByProcess = games
                .Where(g => !string.IsNullOrWhiteSpace(g.ProcessName))
                .GroupBy(g => Safelist.NormalizeName(g.ProcessName), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        }
    }

    public bool Start()
    {
        Stop();

        try
        {
            var scope = new ManagementScope(@"\\.\root\cimv2");
            scope.Connect();

            _startWatcher = new ManagementEventWatcher(scope, new WqlEventQuery("SELECT * FROM Win32_ProcessStartTrace"));
            _startWatcher.EventArrived += OnProcessStarted;
            _startWatcher.Start();

            _stopWatcher = new ManagementEventWatcher(scope, new WqlEventQuery("SELECT * FROM Win32_ProcessStopTrace"));
            _stopWatcher.EventArrived += OnProcessStopped;
            _stopWatcher.Start();

            LogEmitted?.Invoke("Monitor WMI de jogos iniciado (0% CPU em repouso).");
            return true;
        }
        catch (Exception ex)
        {
            LogEmitted?.Invoke($"Aviso: não foi possível iniciar o monitor WMI ({ex.Message}). Modo manual continua disponível.");
            Stop();
            return false;
        }
    }

    public void Stop()
    {
        CancelGracePeriod();

        if (_startWatcher is not null)
        {
            try
            {
                _startWatcher.EventArrived -= OnProcessStarted;
                _startWatcher.Stop();
            }
            catch
            {
                // Ignora erro ao parar WMI
            }
            finally
            {
                _startWatcher.Dispose();
                _startWatcher = null;
            }
        }

        if (_stopWatcher is not null)
        {
            try
            {
                _stopWatcher.EventArrived -= OnProcessStopped;
                _stopWatcher.Stop();
            }
            catch
            {
                // Ignora erro ao parar WMI
            }
            finally
            {
                _stopWatcher.Dispose();
                _stopWatcher = null;
            }
        }
    }

    /// <summary>
    /// Lista janelas visíveis de nível superior abertas agora (filtrando Safelist e Explorer)
    /// para o botão prático "Capturar jogo aberto agora".
    /// </summary>
    public static List<RunningWindowCandidate> GetCapturableVisibleWindows()
    {
        var results = new List<RunningWindowCandidate>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                if (proc.MainWindowHandle == IntPtr.Zero || string.IsNullOrWhiteSpace(proc.MainWindowTitle))
                    continue;

                var normalized = Safelist.NormalizeName(proc.ProcessName);
                if (Safelist.IsProtected(normalized) || !seen.Add(normalized))
                    continue;

                var exePath = proc.MainModule?.FileName;
                if (string.IsNullOrWhiteSpace(exePath) || Safelist.IsProtectedByPath(exePath))
                    continue;

                results.Add(new RunningWindowCandidate(
                    proc.MainWindowTitle.Trim(),
                    normalized,
                    exePath));
            }
            catch
            {
                // Ignora processos sem permissão de leitura
            }
            finally
            {
                proc.Dispose();
            }
        }

        return results.OrderBy(r => r.WindowTitle, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private void OnProcessStarted(object sender, EventArrivedEventArgs e)
    {
        try
        {
            var rawName = e.NewEvent.Properties["ProcessName"]?.Value?.ToString();
            var pidObj = e.NewEvent.Properties["ProcessID"]?.Value;
            if (string.IsNullOrWhiteSpace(rawName) || pidObj is null)
                return;

            var normalized = Safelist.NormalizeName(rawName);
            var pid = Convert.ToInt32(pidObj);

            GameEntry? matchedGame = null;
            bool shouldTrigger = false;

            lock (_sync)
            {
                if (_isPaused)
                    return;

                if (!_gamesByProcess.TryGetValue(normalized, out matchedGame))
                    return;

                // Se um Grace Period estava contando (ex: jogo reiniciou via Anti-Cheat), cancela a restauração!
                if (_gracePeriodCts is not null)
                {
                    _gracePeriodCts.Cancel();
                    _gracePeriodCts.Dispose();
                    _gracePeriodCts = null;
                    _activeGame = matchedGame;
                    _activeGamePid = pid;
                    LogEmitted?.Invoke($"Grace Period cancelado: '{matchedGame.Name}' reabriu dentro da janela de carência.");
                    return;
                }

                if (_activeGame is not null)
                    return;

                _activeGame = matchedGame;
                _activeGamePid = pid;
                shouldTrigger = true;
            }

            if (shouldTrigger && matchedGame is not null)
            {
                LogEmitted?.Invoke($"Jogo detectado via WMI: '{matchedGame.Name}' (PID {pid}).");
                GameDetected?.Invoke(matchedGame, pid);
            }
        }
        catch
        {
            // Mantém o watcher resiliente a eventos malformados
        }
    }

    private void OnProcessStopped(object sender, EventArrivedEventArgs e)
    {
        try
        {
            var rawName = e.NewEvent.Properties["ProcessName"]?.Value?.ToString();
            if (string.IsNullOrWhiteSpace(rawName))
                return;

            var normalized = Safelist.NormalizeName(rawName);
            GameEntry? exitedGame;
            int graceSeconds;
            CancellationTokenSource cts;

            lock (_sync)
            {
                if (_activeGame is null)
                    return;

                var activeNormalized = Safelist.NormalizeName(_activeGame.ProcessName);
                if (!normalized.Equals(activeNormalized, StringComparison.OrdinalIgnoreCase))
                    return;

                // Verifica se ainda existe outra instância do mesmo jogo rodando
                if (IsProcessStillRunning(activeNormalized))
                    return;

                exitedGame = _activeGame;
                graceSeconds = _gracePeriodSeconds;
                _gracePeriodCts?.Cancel();
                _gracePeriodCts?.Dispose();
                cts = new CancellationTokenSource();
                _gracePeriodCts = cts;
            }

            LogEmitted?.Invoke($"'{exitedGame.Name}' fechado. Aguardando Grace Period de {graceSeconds}s antes de restaurar...");

            _ = Task.Run(async () =>
            {
                try
                {
                    if (graceSeconds > 0)
                        await Task.Delay(TimeSpan.FromSeconds(graceSeconds), cts.Token).ConfigureAwait(false);

                    lock (_sync)
                    {
                        if (cts.IsCancellationRequested)
                            return;

                        _activeGame = null;
                        _activeGamePid = null;
                        _gracePeriodCts?.Dispose();
                        _gracePeriodCts = null;
                    }

                    GameExitedAfterGracePeriod?.Invoke(exitedGame);
                }
                catch (OperationCanceledException)
                {
                    // Cancelado porque o jogo reabriu dentro do Grace Period
                }
            });
        }
        catch
        {
            // Mantém o watcher resiliente
        }
    }

    private static bool IsProcessStillRunning(string normalizedName)
    {
        var procs = Process.GetProcessesByName(normalizedName);
        var any = procs.Length > 0;
        foreach (var p in procs)
            p.Dispose();
        return any;
    }

    private void CancelGracePeriod()
    {
        lock (_sync)
        {
            _gracePeriodCts?.Cancel();
            _gracePeriodCts?.Dispose();
            _gracePeriodCts = null;
            _activeGame = null;
            _activeGamePid = null;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        Stop();
    }
}
