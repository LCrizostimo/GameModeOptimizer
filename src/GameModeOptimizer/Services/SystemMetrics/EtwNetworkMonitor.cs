using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using GameModeOptimizer.Core;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

namespace GameModeOptimizer.Services.SystemMetrics;

public sealed record EtwNetworkSampleResult(
    Dictionary<int, double> KbpsByPid,
    bool Succeeded,
    string? WarningMessage);

/// <summary>
/// Monitor de tráfego de rede real (KB/s) por PID usando ETW sob demanda
/// (KernelTraceEventParser.Keywords.NetworkTCPIP).
/// Reutilizável tanto para a janela de 15s (Scanner) quanto para a checagem rápida de 2s (Downloads Ativos).
/// Garante encerramento limpo da sessão ETW (sem sessões zumbi) e fallback gracioso se o NT Kernel Logger estiver ocupado.
/// </summary>
public sealed class EtwNetworkMonitor
{
    public async Task<EtwNetworkSampleResult> SampleNetworkKbpsAsync(
        TimeSpan duration,
        Action<string>? log = null,
        CancellationToken cancellationToken = default)
    {
        if (duration <= TimeSpan.Zero)
            return new EtwNetworkSampleResult(new Dictionary<int, double>(), true, null);

        var bytesByPid = new ConcurrentDictionary<int, long>();
        var stopwatch = Stopwatch.StartNew();

        return await Task.Run(() =>
        {
            TraceEventSession? session = null;
            try
            {
                session = new TraceEventSession(KernelTraceEventParser.KernelSessionName)
                {
                    StopOnDispose = true
                };

                try
                {
                    session.EnableKernelProvider(KernelTraceEventParser.Keywords.NetworkTCPIP);
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or COMException or InvalidOperationException)
                {
                    var warn = $"ETW de rede indisponível (NT Kernel Logger ocupado ou sem permissão: {ex.Message}). Continuando sem métrica de rede.";
                    log?.Invoke(warn);
                    return new EtwNetworkSampleResult(new Dictionary<int, double>(), false, warn);
                }

                var kernel = session.Source.Kernel;
                kernel.TcpIpRecv += data => AddBytes(bytesByPid, data.ProcessID, data.size);
                kernel.TcpIpSend += data => AddBytes(bytesByPid, data.ProcessID, data.size);
                kernel.TcpIpRecvIPV6 += data => AddBytes(bytesByPid, data.ProcessID, data.size);
                kernel.TcpIpSendIPV6 += data => AddBytes(bytesByPid, data.ProcessID, data.size);
                kernel.UdpIpRecv += data => AddBytes(bytesByPid, data.ProcessID, data.size);
                kernel.UdpIpSend += data => AddBytes(bytesByPid, data.ProcessID, data.size);
                kernel.UdpIpRecvIPV6 += data => AddBytes(bytesByPid, data.ProcessID, data.size);
                kernel.UdpIpSendIPV6 += data => AddBytes(bytesByPid, data.ProcessID, data.size);

                using var timerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timerCts.CancelAfter(duration);

                using var registration = timerCts.Token.Register(() =>
                {
                    try
                    {
                        session.Stop(noThrow: true);
                    }
                    catch
                    {
                        // Garante que nunca lance exceção no callback de cancelamento
                    }
                });

                stopwatch.Restart();
                session.Source.Process();
                stopwatch.Stop();

                var elapsedSeconds = Math.Max(0.25, stopwatch.Elapsed.TotalSeconds);
                var result = new Dictionary<int, double>(bytesByPid.Count);
                foreach (var kvp in bytesByPid)
                {
                    var kbps = (kvp.Value / 1024.0) / elapsedSeconds;
                    result[kvp.Key] = Math.Round(kbps, 1);
                }

                return new EtwNetworkSampleResult(result, true, null);
            }
            catch (OperationCanceledException)
            {
                return new EtwNetworkSampleResult(new Dictionary<int, double>(), false, "Coleta ETW cancelada.");
            }
            catch (Exception ex)
            {
                var warn = $"Aviso na coleta ETW de rede: {ex.Message}.";
                log?.Invoke(warn);
                return new EtwNetworkSampleResult(new Dictionary<int, double>(), false, warn);
            }
            finally
            {
                if (session is not null)
                {
                    try
                    {
                        session.Stop(noThrow: true);
                    }
                    catch
                    {
                        // Ignora erro ao parar no cleanup
                    }

                    session.Dispose();
                }
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Conveniência para a checagem rápida de downloads ativos (2s na Etapa 4):
    /// retorna o tráfego somado (KB/s) por nome normalizado de processo.
    /// </summary>
    public async Task<Dictionary<string, double>> SampleNetworkKbpsByProcessNameAsync(
        TimeSpan duration,
        Action<string>? log = null,
        CancellationToken cancellationToken = default)
    {
        var pidSample = await SampleNetworkKbpsAsync(duration, log, cancellationToken).ConfigureAwait(false);
        var byName = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        if (pidSample.KbpsByPid.Count == 0)
            return byName;

        foreach (var kvp in pidSample.KbpsByPid)
        {
            try
            {
                using var proc = Process.GetProcessById(kvp.Key);
                var name = Safelist.NormalizeName(proc.ProcessName);
                byName[name] = Math.Round(byName.GetValueOrDefault(name) + kvp.Value, 1);
            }
            catch
            {
                // Processo já encerrado
            }
        }

        return byName;
    }

    private static void AddBytes(ConcurrentDictionary<int, long> map, int pid, int size)
    {
        if (pid <= 0 || size <= 0)
            return;

        map.AddOrUpdate(pid, size, (_, prev) => prev + size);
    }
}
