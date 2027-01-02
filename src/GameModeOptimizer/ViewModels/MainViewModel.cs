using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GameModeOptimizer.Core;
using GameModeOptimizer.Models;
using GameModeOptimizer.Services.Monitoring;
using GameModeOptimizer.Services.Optimization;
using GameModeOptimizer.Services.SystemMetrics;
using Microsoft.Win32;

namespace GameModeOptimizer.ViewModels;

public sealed record ProfileOption(GameProfileType Profile, string Label)
{
    public override string ToString() => Label;
}

public sealed record ReportProcessItem(
    string DisplayName,
    string ProcessName,
    double RamFreedMb,
    bool ShouldRelaunch)
{
    public string ProcessSubtitle => $"{ProcessName}.exe";
    public string RamDisplay => RamFreedMb >= 1024
        ? $"{RamFreedMb / 1024.0:F2} GB"
        : $"{RamFreedMb:F0} MB";
    public string RelaunchText => ShouldRelaunch ? "Reabrir ao sair" : "Não reabrir";
}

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
    private string _currentSortColumn = string.Empty;
    private bool _sortDescending = true;
    private bool _isUpdatingBulkSelection;
    private bool _allApprovedChecked;
    private bool _allRelaunchChecked;
    private bool _isCapturePickerVisible;
    private int _gracePeriodSeconds = 8;
    private bool _isAutoDetectionPaused;
    private string _autoDetectionStatusText = "Detecção automática ativa";
    private int _selectedTabIndex;
    private string _storageModeText;
    private string _lastSessionSummary = "Nenhuma sessão registrada ainda.";
    private string _ramFreedText = "0 MB";
    private string _ramBeforeAfterText = "Aguardando primeira sessão";
    private string _processesClosedText = "0";
    private string _servicesPausedText = "0";
    private bool _hasSessionReport;
    private string _reportHeaderText = string.Empty;
    private string _reportSubtitleText = string.Empty;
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
        Games = new ObservableCollection<GameEntryRowViewModel>();
        RunningWindows = new ObservableCollection<RunningWindowCandidate>();
        ReportProcesses = new ObservableCollection<ReportProcessItem>();
        ReportActions = new ObservableCollection<string>();
        _gracePeriodSeconds = config.GracePeriodSeconds is >= 0 and <= 60 ? config.GracePeriodSeconds : 8;

        LoadSavedAppsIntoScannerList(config);
        LoadSavedGames(config);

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
        SortByApproveCommand = new RelayCommand(() => ApplySort("Approve"));
        SortByRelaunchCommand = new RelayCommand(() => ApplySort("Relaunch"));
        SortByRamCommand = new RelayCommand(() => ApplySort("Ram"));
        SortByCpuCommand = new RelayCommand(() => ApplySort("Cpu"));
        SortByGpuCommand = new RelayCommand(() => ApplySort("Gpu"));
        SortByNetworkCommand = new RelayCommand(() => ApplySort("Network"));
        AddGameFromExeCommand = new RelayCommand(AddGameFromExe);
        OpenCapturePickerCommand = new RelayCommand(OpenCapturePicker);
        CloseCapturePickerCommand = new RelayCommand(() => IsCapturePickerVisible = false);
    }

    public event Action<IReadOnlyList<GameEntry>, int>? GamesConfigurationChanged;

    public ObservableCollection<string> LogEntries { get; }
    public ObservableCollection<ScanResultRowViewModel> ScanResults { get; }
    public ObservableCollection<GameEntryRowViewModel> Games { get; }
    public ObservableCollection<RunningWindowCandidate> RunningWindows { get; }
    public ObservableCollection<ReportProcessItem> ReportProcesses { get; }
    public ObservableCollection<string> ReportActions { get; }
    public IReadOnlyList<ProfileOption> ManualProfiles { get; }

    public RelayCommand ToggleGameModeCommand { get; }
    public RelayCommand RunDryRunCommand { get; }
    public RelayCommand RestoreAllNowCommand { get; }
    public RelayCommand StartScanCommand { get; }
    public RelayCommand CancelScanCommand { get; }
    public RelayCommand SaveScannerSelectionsCommand { get; }
    public RelayCommand SortByApproveCommand { get; }
    public RelayCommand SortByRelaunchCommand { get; }
    public RelayCommand SortByRamCommand { get; }
    public RelayCommand SortByCpuCommand { get; }
    public RelayCommand SortByGpuCommand { get; }
    public RelayCommand SortByNetworkCommand { get; }
    public RelayCommand AddGameFromExeCommand { get; }
    public RelayCommand OpenCapturePickerCommand { get; }
    public RelayCommand CloseCapturePickerCommand { get; }

    public string ApproveHeaderText => FormatSortHeader("Aprovar", "Approve");
    public string RelaunchHeaderText => FormatSortHeader("Reabrir", "Relaunch");
    public string RamHeaderText => FormatSortHeader("RAM", "Ram");
    public string CpuHeaderText => FormatSortHeader("CPU", "Cpu");
    public string GpuHeaderText => FormatSortHeader("GPU / VRAM", "Gpu");
    public string NetworkHeaderText => FormatSortHeader("Rede", "Network");

    public bool AllApprovedChecked
    {
        get => _allApprovedChecked;
        set
        {
            if (SetProperty(ref _allApprovedChecked, value) && !_isUpdatingBulkSelection)
            {
                _isUpdatingBulkSelection = true;
                try
                {
                    foreach (var row in ScanResults)
                        row.IsApprovedToClose = value;
                }
                finally
                {
                    _isUpdatingBulkSelection = false;
                }
            }
        }
    }

    public bool AllRelaunchChecked
    {
        get => _allRelaunchChecked;
        set
        {
            if (SetProperty(ref _allRelaunchChecked, value) && !_isUpdatingBulkSelection)
            {
                _isUpdatingBulkSelection = true;
                try
                {
                    foreach (var row in ScanResults)
                        row.RelaunchAfterGame = value;
                }
                finally
                {
                    _isUpdatingBulkSelection = false;
                }
            }
        }
    }

    public bool IsCapturePickerVisible
    {
        get => _isCapturePickerVisible;
        set => SetProperty(ref _isCapturePickerVisible, value);
    }

    public int GracePeriodSeconds
    {
        get => _gracePeriodSeconds;
        set
        {
            var clamped = Math.Clamp(value, 0, 60);
            if (SetProperty(ref _gracePeriodSeconds, clamped))
            {
                SaveGamesConfig();
            }
        }
    }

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

    public bool HasSessionReport
    {
        get => _hasSessionReport;
        private set => SetProperty(ref _hasSessionReport, value);
    }

    public string ReportHeaderText
    {
        get => _reportHeaderText;
        private set => SetProperty(ref _reportHeaderText, value);
    }

    public string ReportSubtitleText
    {
        get => _reportSubtitleText;
        private set => SetProperty(ref _reportSubtitleText, value);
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

        // Atualiza relatório detalhado no Dashboard (facilita comparar perfis)
        var profileLabel = ManualProfiles.FirstOrDefault(p => p.Profile == log.Profile)?.Label ?? log.Profile.ToString();
        ReportHeaderText = log.IsDryRun
            ? $"Relatório da Simulação — {profileLabel}"
            : $"Relatório da Sessão — {profileLabel}";

        ReportSubtitleText = log.IsDryRun
            ? $"{log.ClosedProcesses.Count} app(s) seriam fechados (~{RamFreedText} RAM) • {log.PausedServices.Count} serviço(s) pausados. Troque o perfil acima e clique em Simular para comparar."
            : $"{log.ClosedProcesses.Count} app(s) fechados (~{RamFreedText} RAM) • {log.PausedServices.Count} serviço(s) pausados.";

        ReportProcesses.Clear();
        foreach (var proc in log.ClosedProcesses.OrderByDescending(p => p.RamFreedMb))
        {
            ReportProcesses.Add(new ReportProcessItem(
                proc.DisplayName,
                proc.ProcessName,
                proc.RamFreedMb,
                proc.ShouldRelaunch));
        }

        ReportActions.Clear();
        foreach (var svc in log.PausedServices)
        {
            ReportActions.Add($"Serviço: {svc.ServiceName}");
        }
        if (log.Telemetry.DnsFlushed)
            ReportActions.Add("Flush DNS (ipconfig /flushdns)");
        if (log.Telemetry.StandbyListCleared)
            ReportActions.Add("Limpar Standby List (RAM)");
        if (log.Profile is GameProfileType.AaaImmersion or GameProfileType.Extreme)
            ReportActions.Add("Plano de Energia: Alto Desempenho");

        HasSessionReport = true;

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

            ClearScanResults();
            foreach (var item in report.Items)
            {
                AddScanResultRow(new ScanResultRowViewModel(item));
            }
            SyncMasterCheckboxes();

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
        ClearScanResults();
        foreach (var app in config.ManagedApps.Where(a => a.IsApprovedToClose))
        {
            AddScanResultRow(new ScanResultRowViewModel(new ScanResultItem
            {
                DisplayName = app.DisplayName,
                ProcessName = app.ProcessName,
                ExecutablePath = app.ExecutablePath,
                IsApprovedToClose = app.IsApprovedToClose,
                RelaunchAfterGame = app.RelaunchAfterGame,
                SafetyTags = AppTagsClassifier.GetSafetyTags(app.ProcessName)
            }));
        }
        SyncMasterCheckboxes();
    }

    private void ClearScanResults()
    {
        foreach (var row in ScanResults)
            row.PropertyChanged -= OnScanRowPropertyChanged;
        ScanResults.Clear();
    }

    private void AddScanResultRow(ScanResultRowViewModel row)
    {
        row.PropertyChanged += OnScanRowPropertyChanged;
        ScanResults.Add(row);
    }

    private void OnScanRowPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_isUpdatingBulkSelection)
            return;

        if (e.PropertyName is nameof(ScanResultRowViewModel.IsApprovedToClose) or nameof(ScanResultRowViewModel.RelaunchAfterGame))
        {
            SyncMasterCheckboxes();
        }
    }

    private void SyncMasterCheckboxes()
    {
        _isUpdatingBulkSelection = true;
        try
        {
            AllApprovedChecked = ScanResults.Count > 0 && ScanResults.All(r => r.IsApprovedToClose);
            AllRelaunchChecked = ScanResults.Count > 0 && ScanResults.All(r => r.RelaunchAfterGame);
        }
        finally
        {
            _isUpdatingBulkSelection = false;
        }
    }

    private string FormatSortHeader(string label, string columnKey)
    {
        if (_currentSortColumn != columnKey)
            return label;

        return _sortDescending ? $"{label} ▼" : $"{label} ▲";
    }

    private void ApplySort(string columnKey)
    {
        if (_currentSortColumn == columnKey)
        {
            _sortDescending = !_sortDescending;
        }
        else
        {
            _currentSortColumn = columnKey;
            _sortDescending = true; // 1º clique sempre decrescente
        }

        var rows = ScanResults.ToList();
        IEnumerable<ScanResultRowViewModel> sorted = columnKey switch
        {
            "Approve" => _sortDescending
                ? rows.OrderByDescending(r => r.IsApprovedToClose).ThenByDescending(r => r.Model.RamMb)
                : rows.OrderBy(r => r.IsApprovedToClose).ThenByDescending(r => r.Model.RamMb),
            "Relaunch" => _sortDescending
                ? rows.OrderByDescending(r => r.RelaunchAfterGame).ThenByDescending(r => r.Model.RamMb)
                : rows.OrderBy(r => r.RelaunchAfterGame).ThenByDescending(r => r.Model.RamMb),
            "Ram" => _sortDescending
                ? rows.OrderByDescending(r => r.Model.RamMb)
                : rows.OrderBy(r => r.Model.RamMb),
            "Cpu" => _sortDescending
                ? rows.OrderByDescending(r => r.Model.CpuPercent)
                : rows.OrderBy(r => r.Model.CpuPercent),
            "Gpu" => _sortDescending
                ? rows.OrderByDescending(r => r.Model.VramMb).ThenByDescending(r => r.Model.GpuPercent)
                : rows.OrderBy(r => r.Model.VramMb).ThenBy(r => r.Model.GpuPercent),
            "Network" => _sortDescending
                ? rows.OrderByDescending(r => r.Model.NetworkKbps)
                : rows.OrderBy(r => r.Model.NetworkKbps),
            _ => rows
        };

        var orderedList = sorted.ToList();
        ScanResults.Clear();
        foreach (var row in orderedList)
            ScanResults.Add(row);

        OnPropertyChanged(nameof(ApproveHeaderText));
        OnPropertyChanged(nameof(RelaunchHeaderText));
        OnPropertyChanged(nameof(RamHeaderText));
        OnPropertyChanged(nameof(CpuHeaderText));
        OnPropertyChanged(nameof(GpuHeaderText));
        OnPropertyChanged(nameof(NetworkHeaderText));
    }

    private void LoadSavedGames(AppConfig config)
    {
        Games.Clear();
        foreach (var game in config.Games)
        {
            Games.Add(new GameEntryRowViewModel(game, SaveGamesConfig, RemoveGame));
        }
    }

    private void AddGameFromExe()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Selecione o executável (.exe) do jogo",
            Filter = "Executáveis (*.exe)|*.exe",
            CheckFileExists = true
        };

        if (dialog.ShowDialog() != true)
            return;

        var exePath = dialog.FileName;
        var processName = Safelist.NormalizeName(Path.GetFileNameWithoutExtension(exePath));
        if (Safelist.IsProtected(processName) || Safelist.IsProtectedByPath(exePath))
        {
            AddLog($"'{processName}' faz parte da Safelist do sistema e não pode ser cadastrado como jogo.");
            return;
        }

        AddOrFocusGame(Path.GetFileNameWithoutExtension(exePath), processName, exePath);
    }

    private void OpenCapturePicker()
    {
        RunningWindows.Clear();
        foreach (var candidate in GameProcessWatcher.GetCapturableVisibleWindows())
        {
            RunningWindows.Add(candidate);
        }

        IsCapturePickerVisible = true;
    }

    public void CaptureRunningWindow(RunningWindowCandidate candidate)
    {
        AddOrFocusGame(candidate.WindowTitle, candidate.ProcessName, candidate.ExecutablePath);
        IsCapturePickerVisible = false;
    }

    private void AddOrFocusGame(string name, string processName, string executablePath)
    {
        var normalized = Safelist.NormalizeName(processName);
        if (Games.Any(g => Safelist.NormalizeName(g.Model.ProcessName).Equals(normalized, StringComparison.OrdinalIgnoreCase)))
        {
            AddLog($"O jogo '{name}' ({normalized}.exe) já está cadastrado.");
            return;
        }

        var entry = new GameEntry
        {
            Name = name,
            ProcessName = normalized,
            ExecutablePath = executablePath,
            Profile = GameProfileType.AaaImmersion,
            DownloadPolicy = DownloadPolicy.AskOnScreen,
            CloseDiscord = false
        };

        Games.Add(new GameEntryRowViewModel(entry, SaveGamesConfig, RemoveGame));
        SaveGamesConfig();
        AddLog($"Jogo cadastrado: '{name}' ({normalized}.exe).");
    }

    private void RemoveGame(GameEntryRowViewModel row)
    {
        if (Games.Remove(row))
        {
            SaveGamesConfig();
            AddLog($"Jogo removido: '{row.Name}'.");
        }
    }

    private void SaveGamesConfig()
    {
        _config = _configStore.LoadConfig();
        _config.GracePeriodSeconds = _gracePeriodSeconds;
        _config.Games = Games.Select(g => g.Model).ToList();
        _configStore.SaveConfig(_config);
        GamesConfigurationChanged?.Invoke(_config.Games, _config.GracePeriodSeconds);
    }
}
