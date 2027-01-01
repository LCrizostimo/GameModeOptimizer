using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GameModeOptimizer.Core;
using GameModeOptimizer.Models;
using GameModeOptimizer.Services.SystemMetrics;
using GameModeOptimizer.Views;

namespace GameModeOptimizer.Services.Monitoring;

/// <summary>
/// Executa a checagem rápida de 2 segundos via ETW nos apps com capacidade de download
/// antes de encerrá-los e aplica a política configurada para o jogo (Perguntar, Priorizar Jogo ou Proteger).
/// </summary>
public sealed class ActiveDownloadGuard
{
    private readonly EtwNetworkMonitor _networkMonitor;
    private readonly FullscreenDetector _fullscreenDetector;
    private readonly Func<Func<Task<HashSet<string>>>, Task<HashSet<string>>> _invokeBannerOnUi;

    public ActiveDownloadGuard(
        EtwNetworkMonitor networkMonitor,
        FullscreenDetector fullscreenDetector,
        Func<Func<Task<HashSet<string>>>, Task<HashSet<string>>> invokeBannerOnUi)
    {
        _networkMonitor = networkMonitor;
        _fullscreenDetector = fullscreenDetector;
        _invokeBannerOnUi = invokeBannerOnUi;
    }

    public async Task<HashSet<string>> EvaluateActiveDownloadsAsync(
        AppConfig config,
        GameEntry game,
        Action<string> log,
        CancellationToken cancellationToken = default)
    {
        var keepOpen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (game.DownloadPolicy == DownloadPolicy.PrioritizeGame)
        {
            log($"Política de downloads ({game.Name}): Prioridade Total ao Jogo — sem alerta.");
            return keepOpen;
        }

        var downloadCandidates = config.ManagedApps
            .Where(a => a.IsApprovedToClose && (a.IsDownloadCapable || AppTagsClassifier.IsDownloadCapable(a.ProcessName)))
            .ToList();

        if (downloadCandidates.Count == 0)
            return keepOpen;

        log("Verificando downloads ativos por 2s via ETW...");
        var trafficByProcess = await _networkMonitor
            .SampleNetworkKbpsByProcessNameAsync(TimeSpan.FromSeconds(2), log, cancellationToken)
            .ConfigureAwait(false);

        var threshold = config.DownloadThresholdKbps > 0 ? config.DownloadThresholdKbps : 200.0;
        var activeDownloads = new List<ActiveDownloadItemViewModel>();

        foreach (var app in downloadCandidates)
        {
            var normalized = Safelist.NormalizeName(app.ProcessName);
            if (trafficByProcess.TryGetValue(normalized, out var kbps) && kbps >= threshold)
            {
                activeDownloads.Add(new ActiveDownloadItemViewModel
                {
                    DisplayName = app.DisplayName,
                    ProcessName = normalized,
                    SpeedKbps = kbps,
                    KeepOpen = true
                });
            }
        }

        if (activeDownloads.Count == 0)
        {
            log("Nenhum download ativo acima de 200 KB/s detectado.");
            return keepOpen;
        }

        if (game.DownloadPolicy == DownloadPolicy.ProtectDownloads)
        {
            foreach (var item in activeDownloads)
            {
                keepOpen.Add(item.ProcessName);
                log($"Download ativo protegido automaticamente: {item.DisplayName} ({item.SpeedDisplay}).");
            }

            return keepOpen;
        }

        // Política: AskOnScreen (Perguntar na hora via mini-banner sem roubar foco)
        var placement = _fullscreenDetector.GetPlacementInfo();
        if (placement.IsExclusiveFullscreen && !placement.HasSecondaryMonitor)
        {
            // Fallback seguro para Tela Cheia Exclusiva em monitor único: nunca tenta forçar janela por cima
            foreach (var item in activeDownloads)
            {
                keepOpen.Add(item.ProcessName);
            }

            log($"Tela Cheia Exclusiva detectada em monitor único — fallback seguro manteve {activeDownloads.Count} download(s) ativo(s) aberto(s) sem minimizar o jogo.");
            return keepOpen;
        }

        var timeout = config.DownloadBannerTimeoutSeconds is >= 3 and <= 30
            ? config.DownloadBannerTimeoutSeconds
            : 10;

        log($"Exibindo mini-banner de downloads ativos ({activeDownloads.Count} app(s), {(placement.HasSecondaryMonitor ? "2º monitor" : "canto superior direito")})...");

        var userChoice = await _invokeBannerOnUi(() =>
        {
            var banner = new DownloadBannerWindow(activeDownloads, placement.TargetWorkingAreaPixels, timeout);
            return banner.ShowAndWaitAsync();
        }).ConfigureAwait(false);

        return userChoice;
    }
}
