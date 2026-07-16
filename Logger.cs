using System;
using System.Diagnostics;
using System.IO;

namespace BluetoothKeepAlive;

/// <summary>
/// Simple thread-safe file logger.
/// Logs are written to the same folder as the executable by default.
/// If the program folder is not writable (e.g. Program Files), falls back to
/// %LocalAppData%\BluetoothKeepAlive\Logs\keepalive_YYYY-MM-DD.log
/// </summary>
public static class Logger
{
    // Use the executable's directory as the primary log location
    private static readonly string PrimaryLogDirectory = Path.GetDirectoryName(
        Environment.ProcessPath ?? string.Empty) ?? AppContext.BaseDirectory;

    private static readonly string FallbackLogDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "BluetoothKeepAlive", "Logs");

    private static string? _activeLogDirectory;
    private static bool _directoryLogged;
    private static readonly object Lock = new();

    /// <summary>
    /// Write a timestamped log entry.
    /// </summary>
    public static void Log(string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {message}";

        lock (Lock)
        {
            try
            {
                string logDir = GetLogDirectory();
                Directory.CreateDirectory(logDir);
                string logFile = Path.Combine(logDir,
                    $"keepalive_{DateTime.Now:yyyy-MM-dd}.log");
                File.AppendAllText(logFile, line + Environment.NewLine);

                // On first successful write, record where logs are stored
                if (!_directoryLogged)
                {
                    _directoryLogged = true;
                    string dirLine = $"[日志目录：{logDir}]";
                    File.AppendAllText(logFile, dirLine + Environment.NewLine);
                    Debug.WriteLine(dirLine);
                }
            }
            catch
            {
                // Logging must never crash the app
            }
        }

        Debug.WriteLine(line);
    }

    /// <summary>
    /// Returns the currently active log directory.
    /// </summary>
    public static string GetLogDirectory()
    {
        if (_activeLogDirectory != null)
            return _activeLogDirectory;

        lock (Lock)
        {
            if (_activeLogDirectory != null)
                return _activeLogDirectory;

            // Try primary (program directory) first
            if (IsDirectoryWritable(PrimaryLogDirectory))
            {
                _activeLogDirectory = PrimaryLogDirectory;
            }
            else
            {
                _activeLogDirectory = FallbackLogDirectory;
            }

            return _activeLogDirectory;
        }
    }

    /// <summary>
    /// Tests whether we can create files in the given directory.
    /// </summary>
    private static bool IsDirectoryWritable(string path)
    {
        try
        {
            if (string.IsNullOrEmpty(path))
                return false;

            Directory.CreateDirectory(path);
            string testFile = Path.Combine(path, $".write-test-{Guid.NewGuid():N}");
            File.WriteAllText(testFile, string.Empty);
            File.Delete(testFile);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
