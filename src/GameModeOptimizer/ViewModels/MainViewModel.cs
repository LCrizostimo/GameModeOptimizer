using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GameModeOptimizer.Core;
using GameModeOptimizer.Models;
using GameModeOptimizer.Services.Optimization;
using GameModeOptimizer.Services.SystemMetrics;

namespace GameModeOptimizer.ViewModels;

public sealed record ProfileOption(GameProfileType Profile, string Label);

public sealed class MainViewModel : ObservableObject
{
    private readonly ConfigStore _configStore;
    private readonly SessionOrchestrator _orchestrator;
    private readonly SystemScannerService _scannerService;
    private readonly Action<Action> _dispatchToUi;
    private CancellationTokenSource? _scanCts;
    private AppConfig _config;
    private bool _isGameModeActive;
    private bool _isBusy;
    private bool _isScanning;
    private double _scanProgressPercent;
    private string _scanStatusText = "Clique em 'Escanear Sistema' para coletar 15 segundos de métricas reais.";
    private bool _isAutoDetectionPaused;
    private string _autoDetectionStatusText = "Detecção automática ativa";
    private int _selectedTabIndex;
    private string _storageModeText;
    private string _lastSessionSummary = "Nenhuma sessão registrada ainda.";
    private string _ramFreedText = "0 MB";
    private string _ramBeforeAfterText = "Aguardando primeira sessão";
    private string _processesClosedText = "0";
    private string _servicesPausedText = "0";
    private bool _startWithWindows;
    private ProfileOption _selectedManualProfile;

    public MainViewModel(
        ConfigStore configStore,
        AppConfig config,
        SessionOrchestrator orchestrator,
        SessionLog? lastLog,
        Action<Action> dispatchToUi)
    {
        _configStore = configStore;
        _config = config;
        _orchestrator = orchestrator;
        _scannerService = new SystemScannerService();
        _dispatchToUi = dispatchToUi;

        _startWithWindows = StartupTaskManager.IsEnabled();
        _storageModeText = configStore.IsPortableStorage
            ? $"Modo portátil ({configStore.DataDirectory})"
            : $"Fallback AppData ({configStore.DataDirectory})";

        ProtectedCountText = $"{Safelist.GetAllProtectedNames().Count} processos protegidos";
        LogEntries = new ObservableCollection<string>();
        ScanResults = new ObservableCollection<ScanResultRowViewModel>();

        LoadSavedAppsIntoScannerList(config);

        ManualProfiles = new List<ProfileOption>
        {
            new(GameProfileType.Competitive, "Competitivo (Foco em Rede)"),
            new(GameProfileType.AaaImmersion, "AAA / Imersão (Foco em Hardware)"),
            new(GameProfileType.Extreme, "Extremo (Híbrido)")
        };
        _selectedManualProfile = ManualProfiles[1];

        _orchestrator.LogEmitted += msg => _dispatchToUi(() => LogEntries.Insert(0, msg));
        _orchestrator.SessionUpdated += session => _dispatchToUi(() => ApplySessionLog(session, replaceEvents: false));

        if (lastLog is not null)
        {
            ApplySessionLog(lastLog, replaceEvents: true);
        }
        else
        {
            AddLog("Engine de Otimização e Scanner ETW carregados — Safelist ativa e pronta.");
        }

        ToggleGameModeCommand = new RelayCommand(() => _ = ToggleGameModeAsync(), () => !IsBusy);
        RunDryRunCommand = new RelayCommand(() => _ = RunDryRunAsync(), () => !IsBusy);
        RestoreAllNowCommand = new RelayCommand(() => _ = RestoreAllNowAsync(), () => !IsBusy);
        StartScanCommand = new RelayCommand(() => _ = StartScanAsync(), () => !IsScanning);
        CancelScanCommand = new RelayCommand(CancelScan, () => IsScanning);
        SaveScannerSelectionsCommand = new RelayCommand(SaveScannerSelections, () => !IsScanning && ScanResults.Count > 0);
    }

    public ObservableCollection<string> LogEntries { get; }
    public ObservableCollection<ScanResultRowViewModel> ScanResults { get; }
    public IReadOnlyList<ProfileOption> ManualProfiles { get; }

    public RelayCommand ToggleGameModeCommand { get; }
    public RelayCommand RunDryRunCommand { get; }
    public RelayCommand RestoreAllNowCommand { get; }
    public RelayCommand StartScanCommand { get; }
    public RelayCommand CancelScanCommand { get; }
    public RelayCommand SaveScannerSelectionsCommand { get; }

    public bool IsScanning
    {
        get => _isScanning;
        private set
        {
            if (SetProperty(ref _isScanning, value))
            {
                StartScanCommand.RaiseCanExecuteChanged();
                CancelScanCommand.RaiseCanExecuteChanged();
                SaveScannerSelectionsCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public double ScanProgressPercent
    {
        get => _scanProgressPercent;
        private set => SetProperty(ref _scanProgressPercent, value);
    }

    public string ScanStatusText
    {
        get => _scanStatusText;
        private set => SetProperty(ref _scanStatusText, value);
    }

    public string ProtectedCountText { get; }

    public string StorageModeText
    {
        get => _storageModeText;
        private set => SetProperty(ref _storageModeText, value);
    }

    public ProfileOption SelectedManualProfile
    {
        get => _selectedManualProfile;
        set => SetProperty(ref _selectedManualProfile, value);
    }

    public int SelectedTabIndex
    {
        get => _selectedTabIndex;
        set => SetProperty(ref _selectedTabIndex, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                ToggleGameModeCommand.RaiseCanExecuteChanged();
                RunDryRunCommand.RaiseCanExecuteChanged();
                RestoreAllNowCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsGameModeActive
    {
        get => _isGameModeActive;
        set
        {
            if (SetProperty(ref _isGameModeActive, value))
            {
                OnPropertyChanged(nameof(ModeStatusText));
                OnPropertyChanged(nameof(ToggleButtonText));
            }
        }
    }

    public string ModeStatusText => IsGameModeActive ? "Modo Game Ativo" : "Modo Normal";
    public string ToggleButtonText => IsGameModeActive ? "Desativar Modo Game" : "Ativar Modo Game";

    public bool IsAutoDetectionPaused
    {
        get => _isAutoDetectionPaused;
        set => SetProperty(ref _isAutoDetectionPaused, value);
    }

    public string AutoDetectionStatusText
    {
        get => _autoDetectionStatusText;
        set => SetProperty(ref _autoDetectionStatusText, value);
    }

    public string LastSessionSummary
    {
        get => _lastSessionSummary;
        private set => SetProperty(ref _lastSessionSummary, value);
    }

    public string RamFreedText
    {
        get => _ramFreedText;
        private set => SetProperty(ref _ramFreedText, value);
    }

    public string RamBeforeAfterText
    {
        get => _ramBeforeAfterText;
        private set => SetProperty(ref _ramBeforeAfterText, value);
    }

    public string ProcessesClosedText
    {
        get => _processesClosedText;
        private set => SetProperty(ref _processesClosedText, value);
    }

    public string ServicesPausedText
    {
        get => _servicesPausedText;
        private set => SetProperty(ref _servicesPausedText, value);
    }

    public bool StartWithWindows
    {
        get => _startWithWindows;
        set
        {
            if (SetProperty(ref _startWithWindows, value))
            {
                var ok = StartupTaskManager.SetEnabled(value);
                _config.StartWithWindows = value && ok;
                _configStore.SaveConfig(_config);
                AddLog(ok
                    ? (value ? "Auto-start elevado ativado no Agendador de Tarefas." : "Auto-start removido do Agendador de Tarefas.")
                    : "Não foi possível alterar a tarefa de inicialização.");
            }
        }
    }

    public void SetAutoDetectionPause(bool paused, string label)
    {
        IsAutoDetectionPaused = paused;
        AutoDetectionStatusText = label;
        AddLog(label);
    }

    public void AddLog(string message)
    {
        LogEntries.Insert(0, $"[{DateTime.Now:HH:mm:ss}] {message}");
    }

    public void ApplySessionLog(SessionLog log, bool replaceEvents = true)
    {
        IsGameModeActive = log.IsActive && !log.IsDryRun;
        RamFreedText = log.Telemetry.RamFreedMb >= 1024
            ? $"{log.Telemetry.RamFreedMb / 1024.0:F2} GB"
            : $"{log.Telemetry.RamFreedMb:F0} MB";

        if (log.Telemetry.RamBeforeAvailableMb > 0)
        {
            RamBeforeAfterText = log.IsDryRun
                ? $"Simulação — RAM livre atual: {log.Telemetry.RamBeforeAvailableMb / 1024.0:F1} GB"
                : $"RAM livre: {log.Telemetry.RamBeforeAvailableMb / 1024.0:F1} GB → {log.Telemetry.RamAfterAvailableMb / 1024.0:F1} GB";
        }

        ProcessesClosedText = log.Telemetry.ProcessesClosedCount.ToString();
        ServicesPausedText = log.Telemetry.ServicesPausedCount.ToString();

        LastSessionSummary = log.IsActive && !log.IsDryRun
            ? $"Sessão ativa ({log.TriggerGameName ?? "Manual"}) iniciada às {log.StartedAtUtc.ToLocalTime():HH:mm:ss}."
            : $"Última sessão em {log.StartedAtUtc.ToLocalTime():dd/MM HH:mm} — {(log.IsDryRun ? "Simulação (Dry-Run)" : "Restaurada")}.";

        if (replaceEvents)
        {
            LogEntries.Clear();
            foreach (var ev in log.Events.Reverse<string>())
            {
                LogEntries.Add(ev);
            }
        }
    }

    public async Task ToggleGameModeAsync()
    {
        if (IsBusy)
            return;

        IsBusy = true;
        try
        {
            if (_orchestrator.IsActive)
            {
                await _orchestrator.RestoreAsync();
            }
            else
            {
                _config = _configStore.LoadConfig();
                await _orchestrator.ActivateAsync(_config, SelectedManualProfile.Profile, isDryRun: false);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task RunDryRunAsync()
    {
        if (IsBusy)
            return;

        IsBusy = true;
        try
        {
            _config = _configStore.LoadConfig();
            await _orchestrator.ActivateAsync(_config, SelectedManualProfile.Profile, isDryRun: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task RestoreAllNowAsync()
    {
        if (IsBusy)
            return;

        IsBusy = true;
        try
        {
            var restored = await _orchestrator.RestoreAsync();
            if (restored is null)
            {
                AddLog("Nenhuma sessão registrada para restaurar.");
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task StartScanAsync()
    {
        if (IsScanning)
            return;

        IsScanning = true;
        ScanProgressPercent = 0;
        _scanCts?.Dispose();
        _scanCts = new CancellationTokenSource();

        try
        {
            _config = _configStore.LoadConfig();
            var duration = _config.ScannerDurationSeconds is >= 5 and <= 30 ? _config.ScannerDurationSeconds : 15;
            AddLog($"Iniciando Scanner Inteligente ({duration}s)...");

            var progress = new Progress<ScanProgress>(p =>
            {
                ScanProgressPercent = p.Percent;
                ScanStatusText = p.StatusText;
            });

            var report = await _scannerService.ScanAsync(
                _config,
                duration,
                progress,
                msg => _dispatchToUi(() => AddLog(msg)),
                _scanCts.Token);

            ScanResults.Clear();
            foreach (var item in report.Items)
            {
                ScanResults.Add(new ScanResultRowViewModel(item));
            }

            if (!report.NetworkMetricsAvailable && !string.IsNullOrWhiteSpace(report.WarningMessage))
            {
                ScanStatusText = $"Concluído ({report.Items.Count} apps). Aviso: ETW de rede indisponível nesta coleta.";
            }

            AddLog($"Scanner concluído: {report.Items.Count} aplicativo(s) seguros listados.");
        }
        catch (OperationCanceledException)
        {
            ScanStatusText = "Varredura cancelada pelo usuário.";
            ScanProgressPercent = 0;
            AddLog("Varredura do Scanner cancelada.");
        }
        catch (Exception ex)
        {
            ScanStatusText = $"Erro durante a varredura: {ex.Message}";
            AddLog($"Erro no Scanner Inteligente: {ex.Message}");
        }
        finally
        {
            _scanCts?.Dispose();
            _scanCts = null;
            IsScanning = false;
            SaveScannerSelectionsCommand.RaiseCanExecuteChanged();
        }
    }

    private void CancelScan()
    {
        _scanCts?.Cancel();
    }

    private void SaveScannerSelections()
    {
        _config = _configStore.LoadConfig();

        var byName = _config.ManagedApps
            .GroupBy(a => Safelist.NormalizeName(a.ProcessName), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        foreach (var row in ScanResults)
        {
            var entry = row.ToManagedAppEntry();
            var key = Safelist.NormalizeName(entry.ProcessName);
            if (entry.IsApprovedToClose)
            {
                byName[key] = entry;
            }
            else if (byName.ContainsKey(key))
            {
                byName.Remove(key);
            }
        }

        _config.ManagedApps = byName.Values.OrderBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        _configStore.SaveConfig(_config);

        var approvedCount = _config.ManagedApps.Count(a => a.IsApprovedToClose);
        ScanStatusText = $"Configuração salva em config.json ({approvedCount} aplicativo(s) aprovado(s)).";
        AddLog($"Scanner salvo: {approvedCount} aplicativo(s) aprovado(s) para gerenciamento.");
    }

    private void LoadSavedAppsIntoScannerList(AppConfig config)
    {
        foreach (var app in config.ManagedApps.Where(a => a.IsApprovedToClose))
        {
            ScanResults.Add(new ScanResultRowViewModel(new ScanResultItem
            {
                DisplayName = app.DisplayName,
                ProcessName = app.ProcessName,
                ExecutablePath = app.ExecutablePath,
                IsApprovedToClose = app.IsApprovedToClose,
                RelaunchAfterGame = app.RelaunchAfterGame,
                SafetyTags = AppTagsClassifier.GetSafetyTags(app.ProcessName)
            }));
        }
    }
}
