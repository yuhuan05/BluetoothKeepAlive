using System;
using Microsoft.Win32;

namespace BluetoothKeepAlive;

/// <summary>
/// Manages auto-start via HKCU\Software\Microsoft\Windows\CurrentVersion\Run.
/// No admin privileges required (HKCU).
/// </summary>
public static class AutoStartHelper
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppName = "BluetoothKeepAlive";

    /// <summary>
    /// Check if auto-start is currently enabled.
    /// </summary>
    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            return key?.GetValue(AppName) != null;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Enable auto-start at login.
    /// </summary>
    public static void Enable()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exePath))
                exePath = System.Windows.Forms.Application.ExecutablePath;
            key?.SetValue(AppName, $"\"{exePath}\"");
            Logger.Log("已设置开机启动");
        }
        catch (Exception ex)
        {
            Logger.Log($"设置开机启动失败：{ex.Message}");
        }
    }

    /// <summary>
    /// Disable auto-start.
    /// </summary>
    public static void Disable()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            key?.DeleteValue(AppName, throwOnMissingValue: false);
            Logger.Log("已取消开机启动");
        }
        catch (Exception ex)
        {
            Logger.Log($"取消开机启动失败：{ex.Message}");
        }
    }

    /// <summary>
    /// Toggle auto-start. Returns the new state.
    /// </summary>
    public static bool Toggle()
    {
        if (IsEnabled())
        {
            Disable();
            return false;
        }
        else
        {
            Enable();
            return true;
        }
    }
}
