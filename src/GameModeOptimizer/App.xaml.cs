using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using GameModeOptimizer.Core;
using GameModeOptimizer.Models;
using GameModeOptimizer.Services.Monitoring;
using GameModeOptimizer.Services.Optimization;
using GameModeOptimizer.Services.SystemMetrics;
using GameModeOptimizer.ViewModels;
using GameModeOptimizer.Views;
using Forms = System.Windows.Forms;

namespace GameModeOptimizer;

public partial class App : System.Windows.Application
{
    private SingleInstanceManager? _singleInstance;
    private Forms.NotifyIcon? _notifyIcon;
    private System.Threading.Timer? _pauseResumeTimer;
    private ConfigStore? _configStore;
    private SessionOrchestrator? _orchestrator;
    private GameProcessWatcher? _gameWatcher;
    private ActiveDownloadGuard? _downloadGuard;
    private MainViewModel? _mainViewModel;
    private MainWindow? _mainWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstance = new SingleInstanceManager();
        if (!_singleInstance.IsFirstInstance)
        {
            _singleInstance.SignalFirstInstance();
            Shutdown();
            return;
        }

        _singleInstance.ActivateRequested += () => Dispatcher.Invoke(ShowMainWindow);
        _singleInstance.StartListening();

        _configStore = new ConfigStore();
        var config = _configStore.LoadConfig();
        var lastLog = _configStore.LoadSessionLog();

        _orchestrator = new SessionOrchestrator(_configStore);
        _downloadGuard = new ActiveDownloadGuard(
            new EtwNetworkMonitor(),
            new FullscreenDetector(),
            async uiFunc => await Dispatcher.InvokeAsync(uiFunc).Task.Unwrap());

        _mainViewModel = new MainViewModel(
            _configStore,
            config,
            _orchestrator,
            lastLog,
            action => Dispatcher.Invoke(action));
        _mainWindow = new MainWindow { DataContext = _mainViewModel };

        // Crash / queda de luz recovery check
        if (lastLog is { IsActive: true, IsDryRun: false })
        {
            if (config.AutoRestoreOnCrashRecovery)
            {
                _ = _orchestrator.RecoverIfNeededAsync();
            }
            else
            {
                _mainViewModel.AddLog("AVISO: Sessão anterior não foi finalizada. Clique em 'Restaurar Tudo Agora' na aba Logs.");
            }
        }

        SetupGameWatcher(config);
        SetupSystemTray();

        var startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase))
            && config.StartMinimizedToTray;

        if (!startMinimized)
        {
            ShowMainWindow();
        }
    }

    private void SetupGameWatcher(AppConfig config)
    {
        _gameWatcher = new GameProcessWatcher();
        _gameWatcher.UpdateConfiguration(config.Games, config.GracePeriodSeconds);
        _gameWatcher.LogEmitted += msg => Dispatcher.Invoke(() => _mainViewModel?.AddLog(msg));
        _gameWatcher.GameDetected += (game, pid) => _ = HandleGameDetectedAsync(game, pid);
        _gameWatcher.GameExitedAfterGracePeriod += game => _ = HandleGameExitedAsync(game);
        _gameWatcher.Start();

        if (_mainViewModel is not null)
        {
            _mainViewModel.GamesConfigurationChanged += (games, graceSeconds) =>
                _gameWatcher?.UpdateConfiguration(games, graceSeconds);
        }
    }

    private async Task HandleGameDetectedAsync(GameEntry game, int pid)
    {
        if (_configStore is null || _orchestrator is null || _downloadGuard is null)
            return;

        if (_orchestrator.IsActive)
            return;

        try
        {
            var latestConfig = _configStore.LoadConfig();
            var keepOpen = await _downloadGuard.EvaluateActiveDownloadsAsync(
                latestConfig,
                game,
                msg => Dispatcher.Invoke(() => _mainViewModel?.AddLog(msg)))
                .ConfigureAwait(false);

            await _orchestrator.ActivateAsync(
                latestConfig,
                game.Profile,
                isDryRun: false,
                triggerGame: game,
                triggerGamePid: pid,
                skipProcessNames: keepOpen)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Dispatcher.Invoke(() => _mainViewModel?.AddLog($"Erro na ativação automática ({game.Name}): {ex.Message}"));
        }
    }

    private async Task HandleGameExitedAsync(GameEntry game)
    {
        if (_orchestrator is null || !_orchestrator.IsActive)
            return;

        try
        {
            Dispatcher.Invoke(() => _mainViewModel?.AddLog($"Grace Period finalizado para '{game.Name}'. Iniciando restauração automática..."));
            await _orchestrator.RestoreAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Dispatcher.Invoke(() => _mainViewModel?.AddLog($"Erro na restauração automática ({game.Name}): {ex.Message}"));
        }
    }

    private void SetupSystemTray()
    {
        var menu = new Forms.ContextMenuStrip();

        var openItem = new Forms.ToolStripMenuItem("Abrir Painel");
        openItem.Click += (_, _) => Dispatcher.Invoke(ShowMainWindow);

        var toggleItem = new Forms.ToolStripMenuItem("Ativar / Desativar Modo Game");
        toggleItem.Click += (_, _) => Dispatcher.Invoke(() => _mainViewModel?.ToggleGameModeCommand.Execute(null));

        var pauseMenu = new Forms.ToolStripMenuItem("Pausar detecção automática");
        var pause1Hour = new Forms.ToolStripMenuItem("Por 1 hora");
        pause1Hour.Click += (_, _) => Dispatcher.Invoke(() => PauseAutoDetection(TimeSpan.FromHours(1), "Detecção pausada por 1 hora"));

        var pauseReboot = new Forms.ToolStripMenuItem("Até reiniciar o app");
        pauseReboot.Click += (_, _) => Dispatcher.Invoke(() => PauseAutoDetection(null, "Detecção pausada até reiniciar"));

        var resumeItem = new Forms.ToolStripMenuItem("Retomar agora");
        resumeItem.Click += (_, _) => Dispatcher.Invoke(ResumeAutoDetection);

        pauseMenu.DropDownItems.Add(pause1Hour);
        pauseMenu.DropDownItems.Add(pauseReboot);
        pauseMenu.DropDownItems.Add(new Forms.ToolStripSeparator());
        pauseMenu.DropDownItems.Add(resumeItem);

        var restoreItem = new Forms.ToolStripMenuItem("Restaurar Tudo Agora");
        restoreItem.Click += (_, _) => Dispatcher.Invoke(() => _mainViewModel?.RestoreAllNowCommand.Execute(null));

        var exitItem = new Forms.ToolStripMenuItem("Sair");
        exitItem.Click += (_, _) => Dispatcher.Invoke(ExitApplication);

        menu.Items.Add(openItem);
        menu.Items.Add(toggleItem);
        menu.Items.Add(pauseMenu);
        menu.Items.Add(restoreItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(exitItem);

        _notifyIcon = new Forms.NotifyIcon
        {
            Text = "GameMode Optimizer",
            Icon = LoadTrayIcon(),
            ContextMenuStrip = menu,
            Visible = true
        };

        _notifyIcon.DoubleClick += (_, _) => Dispatcher.Invoke(ShowMainWindow);
    }

    private static Icon LoadTrayIcon()
    {
        try
        {
            var streamInfo = GetResourceStream(new Uri("pack://application:,,,/app_icon.ico"));
            if (streamInfo is not null)
            {
                using var stream = streamInfo.Stream;
                return new Icon(stream);
            }
        }
        catch
        {
            // Fallback para ícone padrão caso recurso não carregue
        }

        return SystemIcons.Shield;
    }

    private void PauseAutoDetection(TimeSpan? duration, string message)
    {
        _pauseResumeTimer?.Dispose();
        _pauseResumeTimer = null;

        if (_gameWatcher is not null)
            _gameWatcher.IsPaused = true;

        _mainViewModel?.SetAutoDetectionPause(true, message);

        if (duration.HasValue)
        {
            _pauseResumeTimer = new System.Threading.Timer(
                _ => Dispatcher.Invoke(ResumeAutoDetection),
                null,
                duration.Value,
                Timeout.InfiniteTimeSpan);
        }
    }

    private void ResumeAutoDetection()
    {
        _pauseResumeTimer?.Dispose();
        _pauseResumeTimer = null;

        if (_gameWatcher is not null)
            _gameWatcher.IsPaused = false;

        _mainViewModel?.SetAutoDetectionPause(false, "Detecção automática ativa");
    }

    private void ShowMainWindow()
    {
        if (_mainWindow is null)
            return;

        if (!_mainWindow.IsVisible)
            _mainWindow.Show();

        if (_mainWindow.WindowState == WindowState.Minimized)
            _mainWindow.WindowState = WindowState.Normal;

        _mainWindow.Activate();
    }

    private void ExitApplication()
    {
        _pauseResumeTimer?.Dispose();
        _gameWatcher?.Dispose();

        if (_notifyIcon is not null)
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
        }

        if (_mainWindow is not null)
        {
            _mainWindow.AllowExit = true;
            _mainWindow.Close();
        }

        _singleInstance?.Dispose();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _pauseResumeTimer?.Dispose();
        _gameWatcher?.Dispose();
        _notifyIcon?.Dispose();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
