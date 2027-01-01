using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using GameModeOptimizer.Models;

namespace GameModeOptimizer.Core;

/// <summary>
/// Gerencia leitura e escrita segura de config.json e session_log.json.
/// Modo portátil: salva ao lado do .exe quando gravável; caso contrário usa %LOCALAPPDATA%\GameModeOptimizer.
/// </summary>
public sealed class ConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public string DataDirectory { get; }
    public string ConfigPath { get; }
    public string SessionLogPath { get; }
    public bool IsPortableStorage { get; }

    public ConfigStore()
    {
        var baseDir = AppContext.BaseDirectory;
        if (IsDirectoryWritable(baseDir))
        {
            DataDirectory = baseDir;
            IsPortableStorage = true;
        }
        else
        {
            DataDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "GameModeOptimizer");
            Directory.CreateDirectory(DataDirectory);
            IsPortableStorage = false;
        }

        ConfigPath = Path.Combine(DataDirectory, "config.json");
        SessionLogPath = Path.Combine(DataDirectory, "session_log.json");
    }

    public AppConfig LoadConfig()
    {
        if (!File.Exists(ConfigPath))
        {
            var defaultConfig = new AppConfig();
            SaveConfig(defaultConfig);
            return defaultConfig;
        }

        try
        {
            var json = File.ReadAllText(ConfigPath);
            return JsonSerializer.Deserialize<AppConfig>(json, JsonOptions) ?? new AppConfig();
        }
        catch
        {
            BackupCorruptedFile(ConfigPath);
            var fallback = new AppConfig();
            SaveConfig(fallback);
            return fallback;
        }
    }

    public void SaveConfig(AppConfig config)
    {
        WriteAtomically(ConfigPath, JsonSerializer.Serialize(config, JsonOptions));
    }

    public SessionLog? LoadSessionLog()
    {
        if (!File.Exists(SessionLogPath))
            return null;

        try
        {
            var json = File.ReadAllText(SessionLogPath);
            return JsonSerializer.Deserialize<SessionLog>(json, JsonOptions);
        }
        catch
        {
            BackupCorruptedFile(SessionLogPath);
            return null;
        }
    }

    public void SaveSessionLog(SessionLog log)
    {
        WriteAtomically(SessionLogPath, JsonSerializer.Serialize(log, JsonOptions));
    }

    private static void WriteAtomically(string path, string content)
    {
        var tempPath = path + ".tmp";
        File.WriteAllText(tempPath, content);
        File.Move(tempPath, path, overwrite: true);
    }

    private static void BackupCorruptedFile(string path)
    {
        try
        {
            var backupPath = path + ".bak";
            File.Copy(path, backupPath, overwrite: true);
        }
        catch
        {
            // Ignora falha ao gerar backup de arquivo corrompido
        }
    }

    private static bool IsDirectoryWritable(string directory)
    {
        try
        {
            var probeFile = Path.Combine(directory, $".write_test_{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probeFile, string.Empty);
            File.Delete(probeFile);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
