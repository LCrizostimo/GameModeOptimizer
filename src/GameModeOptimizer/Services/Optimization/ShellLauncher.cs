using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using GameModeOptimizer.Models;

namespace GameModeOptimizer.Services.Optimization;

/// <summary>
/// Reabre aplicativos do usuário de forma DES-ELEVADA (sem herdar privilégios de Administrador)
/// duplicando o token do processo Explorer (CreateProcessWithTokenW), com suporte a
/// apps Electron/Squirrel (Update.exe --processStart) e Microsoft Store / UWP (shell:AppsFolder).
/// </summary>
public sealed class ShellLauncher
{
    private const uint PROCESS_QUERY_INFORMATION = 0x0400;
    private const uint TOKEN_DUPLICATE = 0x0002;
    private const uint TOKEN_QUERY = 0x0008;
    private const uint TOKEN_ASSIGN_PRIMARY = 0x0001;
    private const uint TOKEN_ADJUST_DEFAULT = 0x0080;
    private const uint TOKEN_ADJUST_SESSIONID = 0x0100;
    private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
    private const uint SE_PRIVILEGE_ENABLED = 0x00000002;
    private const int SecurityImpersonation = 2;
    private const int TokenPrimary = 1;
    private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
    private const uint LOGON_WITH_PROFILE = 0x00000001;

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_PRIVILEGES
    {
        public uint PrivilegeCount;
        public LUID Luid;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool LookupPrivilegeValueW(string? lpSystemName, string lpName, out LUID lpLuid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(
        IntPtr tokenHandle,
        bool disableAllPrivileges,
        ref TOKEN_PRIVILEGES newState,
        uint bufferLength,
        IntPtr previousState,
        IntPtr returnLength);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DuplicateTokenEx(
        IntPtr hExistingToken,
        uint dwDesiredAccess,
        IntPtr lpTokenAttributes,
        int impersonationLevel,
        int tokenType,
        out IntPtr phNewToken);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessWithTokenW(
        IntPtr hToken,
        uint dwLogonFlags,
        string? lpApplicationName,
        string? lpCommandLine,
        uint dwCreationFlags,
        IntPtr lpEnvironment,
        string? lpCurrentDirectory,
        ref STARTUPINFO lpStartupInfo,
        out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    public bool RelaunchRecord(ClosedProcessRecord record, Action<string> log)
    {
        if (!record.ShouldRelaunch)
            return false;

        // 1. Aplicativos Microsoft Store / UWP / MSIX
        if (!string.IsNullOrWhiteSpace(record.AppUserModelId))
        {
            var launched = LaunchViaExplorerArgument($"shell:AppsFolder\\{record.AppUserModelId}");
            log(launched
                ? $"App Store '{record.DisplayName}' reaberto via AppsFolder."
                : $"Aviso: não foi possível reabrir app Store '{record.DisplayName}'.");
            return launched;
        }

        // 2. Executável normal ou Electron/Squirrel (Update.exe --processStart ...)
        var exePath = !string.IsNullOrWhiteSpace(record.RelaunchExecutablePath) && File.Exists(record.RelaunchExecutablePath)
            ? record.RelaunchExecutablePath
            : record.ExecutablePath;

        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            log($"Aviso: executável não encontrado para reabrir '{record.DisplayName}' ({exePath}).");
            return false;
        }

        var args = record.RelaunchArguments;
        var workingDir = Path.GetDirectoryName(exePath);

        if (TryLaunchDeElevated(exePath, args, workingDir))
        {
            log($"App '{record.DisplayName}' reaberto com privilégio padrão do usuário.");
            return true;
        }

        // Fallback seguro via explorer.exe (quando sem argumentos complexos)
        if (string.IsNullOrWhiteSpace(args) && LaunchViaExplorerArgument($"\"{exePath}\""))
        {
            log($"App '{record.DisplayName}' reaberto via shell do Explorer.");
            return true;
        }

        log($"Aviso: falha ao reabrir '{record.DisplayName}' de forma des-elevada.");
        return false;
    }

    private static bool TryLaunchDeElevated(string executablePath, string? arguments, string? workingDirectory)
    {
        EnableIncreaseQuotaPrivilege();

        var shellWnd = GetShellWindow();
        if (shellWnd == IntPtr.Zero)
            return false;

        GetWindowThreadProcessId(shellWnd, out var shellPid);
        if (shellPid == 0)
            return false;

        var shellProcess = OpenProcess(PROCESS_QUERY_INFORMATION, false, shellPid);
        if (shellProcess == IntPtr.Zero)
            return false;

        IntPtr shellToken = IntPtr.Zero;
        IntPtr primaryToken = IntPtr.Zero;

        try
        {
            if (!OpenProcessToken(shellProcess, TOKEN_DUPLICATE | TOKEN_QUERY, out shellToken))
                return false;

            const uint dupAccess = TOKEN_ASSIGN_PRIMARY | TOKEN_DUPLICATE | TOKEN_QUERY | TOKEN_ADJUST_DEFAULT | TOKEN_ADJUST_SESSIONID;
            if (!DuplicateTokenEx(shellToken, dupAccess, IntPtr.Zero, SecurityImpersonation, TokenPrimary, out primaryToken))
                return false;

            var commandLine = string.IsNullOrWhiteSpace(arguments)
                ? $"\"{executablePath}\""
                : $"\"{executablePath}\" {arguments}";

            var startupInfo = new STARTUPINFO
            {
                cb = Marshal.SizeOf<STARTUPINFO>(),
                lpDesktop = @"winsta0\default"
            };

            if (!CreateProcessWithTokenW(
                primaryToken,
                LOGON_WITH_PROFILE,
                null,
                commandLine,
                CREATE_UNICODE_ENVIRONMENT,
                IntPtr.Zero,
                workingDirectory,
                ref startupInfo,
                out var procInfo))
            {
                return false;
            }

            if (procInfo.hProcess != IntPtr.Zero) CloseHandle(procInfo.hProcess);
            if (procInfo.hThread != IntPtr.Zero) CloseHandle(procInfo.hThread);
            return true;
        }
        finally
        {
            if (primaryToken != IntPtr.Zero) CloseHandle(primaryToken);
            if (shellToken != IntPtr.Zero) CloseHandle(shellToken);
            CloseHandle(shellProcess);
        }
    }

    private static bool LaunchViaExplorerArgument(string argument)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = argument,
                UseShellExecute = false
            });
            return p is not null;
        }
        catch
        {
            return false;
        }
    }

    private static void EnableIncreaseQuotaPrivilege()
    {
        if (!OpenProcessToken(Process.GetCurrentProcess().Handle, TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out var token))
            return;

        try
        {
            if (!LookupPrivilegeValueW(null, "SeIncreaseQuotaPrivilege", out var luid))
                return;

            var tp = new TOKEN_PRIVILEGES
            {
                PrivilegeCount = 1,
                Luid = luid,
                Attributes = SE_PRIVILEGE_ENABLED
            };

            AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
        }
        finally
        {
            CloseHandle(token);
        }
    }
}
