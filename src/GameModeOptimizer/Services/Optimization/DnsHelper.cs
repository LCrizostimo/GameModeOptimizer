using System;
using System.Diagnostics;

namespace GameModeOptimizer.Services.Optimization;

public sealed class DnsHelper
{
    public bool FlushDns(bool isDryRun, Action<string> log)
    {
        if (isDryRun)
        {
            log("[SIMULAÇÃO] Executaria 'ipconfig /flushdns'.");
            return true;
        }

        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "ipconfig.exe",
                    Arguments = "/flushdns",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                }
            };

            process.Start();
            process.WaitForExit(5000);
            if (process.ExitCode == 0)
            {
                log("Cache DNS limpo com sucesso (ipconfig /flushdns).");
                return true;
            }

            log($"Aviso: ipconfig /flushdns encerrou com código {process.ExitCode}.");
            return false;
        }
        catch (Exception ex)
        {
            log($"Aviso: falha ao executar flush DNS ({ex.Message}).");
            return false;
        }
    }
}
