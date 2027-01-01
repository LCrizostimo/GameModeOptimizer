using System;
using System.Collections.Generic;
using GameModeOptimizer.Core;
using GameModeOptimizer.Models;

namespace GameModeOptimizer.ViewModels;

public sealed class ScanResultRowViewModel : ObservableObject
{
    private bool _isApprovedToClose;
    private bool _relaunchAfterGame;

    public ScanResultRowViewModel(ScanResultItem model)
    {
        Model = model;
        _isApprovedToClose = model.IsApprovedToClose;
        _relaunchAfterGame = model.RelaunchAfterGame;
    }

    public ScanResultItem Model { get; }

    public string DisplayName => Model.DisplayName;
    public string ProcessSubtitle => Model.InstanceCount > 1
        ? $"{Model.ProcessName}.exe ({Model.InstanceCount} processos)"
        : $"{Model.ProcessName}.exe";

    public string RamDisplay => Model.RamMb >= 1024
        ? $"{Model.RamMb / 1024.0:F2} GB"
        : $"{Model.RamMb:F0} MB";

    public string CpuDisplay => $"{Model.CpuPercent:F1}%";

    public string GpuVramDisplay => Model.VramMb > 0 || Model.GpuPercent > 0
        ? $"{Model.GpuPercent:F0}% / {Model.VramMb:F0} MB"
        : "—";

    public string NetworkDisplay => Model.NetworkKbps >= 1024
        ? $"{Model.NetworkKbps / 1024.0:F2} MB/s"
        : $"{Model.NetworkKbps:F1} KB/s";

    public IReadOnlyList<string> ImpactTags => Model.ImpactTags;
    public IReadOnlyList<string> SafetyTags => Model.SafetyTags;

    public bool IsApprovedToClose
    {
        get => _isApprovedToClose;
        set
        {
            if (SetProperty(ref _isApprovedToClose, value))
            {
                Model.IsApprovedToClose = value;
            }
        }
    }

    public bool RelaunchAfterGame
    {
        get => _relaunchAfterGame;
        set
        {
            if (SetProperty(ref _relaunchAfterGame, value))
            {
                Model.RelaunchAfterGame = value;
            }
        }
    }

    public ManagedAppEntry ToManagedAppEntry()
    {
        var tags = new List<string>(Model.ImpactTags);
        tags.AddRange(Model.SafetyTags);

        return new ManagedAppEntry
        {
            DisplayName = Model.DisplayName,
            ProcessName = Model.ProcessName,
            ExecutablePath = Model.ExecutablePath,
            IsApprovedToClose = IsApprovedToClose,
            RelaunchAfterGame = RelaunchAfterGame,
            ForceKillIfUnresponsive = true,
            IsNetworkConsumer = Model.NetworkKbps >= 50.0 || AppTagsClassifier.IsDownloadCapable(Model.ProcessName),
            IsDownloadCapable = AppTagsClassifier.IsDownloadCapable(Model.ProcessName),
            Tags = tags
        };
    }
}
