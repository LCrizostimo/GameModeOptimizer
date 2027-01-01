using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using GameModeOptimizer.Models;

namespace GameModeOptimizer.Services.Optimization;

/// <summary>
/// Pausa e restaura serviços não-críticos do Windows (BITS, WSearch, Spooler, DoSvc)
/// via Service Control Manager nativo (advapi32.dll), respeitando o estado anterior
/// e tratando ERROR_ACCESS_DENIED (comum no DoSvc) sem travar.
/// </summary>
public sealed class WindowsServiceManager
{
    private const uint SC_MANAGER_CONNECT = 0x0001;
    private const uint SERVICE_QUERY_STATUS = 0x0004;
    private const uint SERVICE_START = 0x0010;
    private const uint SERVICE_STOP = 0x0020;
    private const uint SERVICE_CONTROL_STOP = 0x00000001;

    private const uint SERVICE_STOPPED = 0x00000001;
    private const uint SERVICE_START_PENDING = 0x00000002;
    private const uint SERVICE_STOP_PENDING = 0x00000003;
    private const uint SERVICE_RUNNING = 0x00000004;

    private const int ERROR_ACCESS_DENIED = 5;
    private const int ERROR_SERVICE_DOES_NOT_EXIST = 1060;
    private const int ERROR_SERVICE_NOT_ACTIVE = 1062;
    private const int ERROR_SERVICE_ALREADY_RUNNING = 1056;

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManagerW(string? lpMachineName, string? lpDatabaseName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenServiceW(IntPtr hSCManager, string lpServiceName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool QueryServiceStatus(IntPtr hService, out SERVICE_STATUS lpServiceStatus);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool ControlService(IntPtr hService, uint dwControl, out SERVICE_STATUS lpServiceStatus);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool StartServiceW(IntPtr hService, uint dwNumServiceArgs, IntPtr lpServiceArgVectors);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CloseServiceHandle(IntPtr hSCObject);

    public List<PausedServiceRecord> PauseServices(
        IEnumerable<string> serviceNames,
        bool isDryRun,
        Action<string> log)
    {
        var paused = new List<PausedServiceRecord>();
        var scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero)
        {
            log($"Serviços: não foi possível abrir o SCM (erro Win32 {Marshal.GetLastWin32Error()}).");
            return paused;
        }

        try
        {
            foreach (var name in serviceNames)
            {
                var access = isDryRun ? SERVICE_QUERY_STATUS : (SERVICE_QUERY_STATUS | SERVICE_STOP);
                var service = OpenServiceW(scm, name, access);
                if (service == IntPtr.Zero)
                {
                    var err = Marshal.GetLastWin32Error();
                    if (err == ERROR_ACCESS_DENIED)
                        log($"Serviço '{name}': protegido pelo Windows (acesso negado) — ignorado com segurança.");
                    else if (err == ERROR_SERVICE_DOES_NOT_EXIST)
                        log($"Serviço '{name}': não encontrado neste PC — ignorado.");
                    else
                        log($"Serviço '{name}': não foi possível abrir (erro Win32 {err}).");
                    continue;
                }

                try
                {
                    if (!QueryServiceStatus(service, out var status))
                    {
                        log($"Serviço '{name}': falha ao consultar status.");
                        continue;
                    }

                    if (status.dwCurrentState != SERVICE_RUNNING && status.dwCurrentState != SERVICE_START_PENDING)
                    {
                        log($"Serviço '{name}': já estava parado ({FormatState(status.dwCurrentState)}) — mantido como está.");
                        continue;
                    }

                    if (isDryRun)
                    {
                        log($"[SIMULAÇÃO] Pausaria o serviço '{name}' (estado atual: {FormatState(status.dwCurrentState)}).");
                        paused.Add(new PausedServiceRecord
                        {
                            ServiceName = name,
                            PreviousStatus = FormatState(status.dwCurrentState),
                            PausedAtUtc = DateTime.UtcNow
                        });
                        continue;
                    }

                    if (!ControlService(service, SERVICE_CONTROL_STOP, out _))
                    {
                        var err = Marshal.GetLastWin32Error();
                        if (err == ERROR_ACCESS_DENIED)
                            log($"Serviço '{name}': protegido contra parada pelo Windows (acesso negado) — ignorado.");
                        else if (err != ERROR_SERVICE_NOT_ACTIVE)
                            log($"Serviço '{name}': não pôde ser pausado (erro Win32 {err}).");
                        continue;
                    }

                    WaitForState(service, SERVICE_STOPPED, TimeSpan.FromSeconds(5));
                    paused.Add(new PausedServiceRecord
                    {
                        ServiceName = name,
                        PreviousStatus = "Running",
                        PausedAtUtc = DateTime.UtcNow
                    });
                    log($"Serviço '{name}' pausado temporariamente.");
                }
                finally
                {
                    CloseServiceHandle(service);
                }
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }

        return paused;
    }

    public void RestoreServices(IEnumerable<PausedServiceRecord> records, Action<string> log)
    {
        var scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero)
        {
            log($"Serviços: falha ao abrir SCM para restauração (erro Win32 {Marshal.GetLastWin32Error()}).");
            return;
        }

        try
        {
            foreach (var record in records)
            {
                // Só religa serviços que realmente estavam rodando antes do Modo Game
                if (!string.Equals(record.PreviousStatus, "Running", StringComparison.OrdinalIgnoreCase))
                    continue;

                var service = OpenServiceW(scm, record.ServiceName, SERVICE_QUERY_STATUS | SERVICE_START);
                if (service == IntPtr.Zero)
                {
                    log($"Serviço '{record.ServiceName}': não foi possível abrir para restaurar (erro {Marshal.GetLastWin32Error()}).");
                    continue;
                }

                try
                {
                    if (QueryServiceStatus(service, out var status) && status.dwCurrentState == SERVICE_RUNNING)
                    {
                        log($"Serviço '{record.ServiceName}' já estava em execução.");
                        continue;
                    }

                    if (!StartServiceW(service, 0, IntPtr.Zero))
                    {
                        var err = Marshal.GetLastWin32Error();
                        if (err != ERROR_SERVICE_ALREADY_RUNNING)
                        {
                            log($"Serviço '{record.ServiceName}': falha ao restaurar (erro Win32 {err}).");
                            continue;
                        }
                    }

                    WaitForState(service, SERVICE_RUNNING, TimeSpan.FromSeconds(5));
                    log($"Serviço '{record.ServiceName}' restaurado.");
                }
                finally
                {
                    CloseServiceHandle(service);
                }
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    private static void WaitForState(IntPtr serviceHandle, uint targetState, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (QueryServiceStatus(serviceHandle, out var status) && status.dwCurrentState == targetState)
                return;

            Thread.Sleep(150);
        }
    }

    private static string FormatState(uint state) => state switch
    {
        SERVICE_STOPPED => "Stopped",
        SERVICE_START_PENDING => "StartPending",
        SERVICE_STOP_PENDING => "StopPending",
        SERVICE_RUNNING => "Running",
        _ => $"State({state})"
    };
}
