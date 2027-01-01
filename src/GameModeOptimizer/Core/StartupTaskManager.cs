using System;
using System.Diagnostics;

namespace GameModeOptimizer.Core;

/// <summary>
/// Opção A: gerencia o auto-start opcional via Agendador de Tarefas do Windows
/// com privilégio elevado (/RL HIGHEST), evitando popup de UAC no login.
/// </summary>
public static class StartupTaskManager
{
    private const string TaskName = "GameModeOptimizer_AutoStart";

    public static bool IsEnabled()
    {
        try
        {
            var exitCode = RunSchtasks($"/Query /TN \"{TaskName}\"");
            return exitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    public static bool SetEnabled(bool enable, string? executablePath = null)
    {
        try
        {
            if (!enable)
            {
                RunSchtasks($"/Delete /TN \"{TaskName}\" /F");
                return true;
            }

            var exe = executablePath ?? Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe))
                return false;

            var args = $"/Create /TN \"{TaskName}\" /TR \"\\\"{exe}\\\" --minimized\" /SC ONLOGON /RL HIGHEST /F";
            return RunSchtasks(args) == 0;
        }
        catch
        {
            return false;
        }
    }

    private static int RunSchtasks(string arguments)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }
        };

        process.Start();
        process.WaitForExit(5000);
        return process.ExitCode;
    }
}
