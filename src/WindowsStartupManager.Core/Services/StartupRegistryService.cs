using Microsoft.Win32;
using System.Diagnostics;
using System.IO;

namespace WindowsStartupManager.Core.Services;

public record WindowsStartupEntry(string Name, string Command, string Location, bool IsEnabled);

public interface IStartupRegistryService
{
    bool IsAppStartupEnabled();
    bool SetAppStartupEnabled(bool enabled, string? profileName = null, bool runMinimized = true);
    IReadOnlyList<WindowsStartupEntry> GetExistingStartupItems();
}

public class WindowsStartupRegistryService : IStartupRegistryService
{
    private const string AppKeyName = "WindowsStartupManager";
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public bool IsAppStartupEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
            return key?.GetValue(AppKeyName) != null;
        }
        catch
        {
            return false;
        }
    }

    public bool SetAppStartupEnabled(bool enabled, string? profileName = null, bool runMinimized = true)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true);
            if (key == null) return false;

            if (enabled)
            {
                string exePath = Process.GetCurrentProcess().MainModule?.FileName 
                    ?? Environment.ProcessPath 
                    ?? string.Empty;

                if (string.IsNullOrWhiteSpace(exePath))
                {
                    return false;
                }

                var args = new List<string>();
                if (runMinimized)
                {
                    args.Add("--minimized");
                }
                if (!string.IsNullOrWhiteSpace(profileName))
                {
                    args.Add($"--profile \"{profileName}\"");
                }
                args.Add("--autorun");

                string command = $"\"{exePath}\" {string.Join(" ", args)}";
                key.SetValue(AppKeyName, command);
                return true;
            }
            else
            {
                if (key.GetValue(AppKeyName) != null)
                {
                    key.DeleteValue(AppKeyName, false);
                }
                return true;
            }
        }
        catch
        {
            return false;
        }
    }

    public IReadOnlyList<WindowsStartupEntry> GetExistingStartupItems()
    {
        var list = new List<WindowsStartupEntry>();

        // HKCU Run
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
            if (key != null)
            {
                foreach (var valName in key.GetValueNames())
                {
                    var cmd = key.GetValue(valName)?.ToString() ?? string.Empty;
                    list.Add(new WindowsStartupEntry(valName, cmd, "Registry: HKCU\\Run", true));
                }
            }
        }
        catch { }

        // HKLM Run
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(RunKeyPath, false);
            if (key != null)
            {
                foreach (var valName in key.GetValueNames())
                {
                    var cmd = key.GetValue(valName)?.ToString() ?? string.Empty;
                    list.Add(new WindowsStartupEntry(valName, cmd, "Registry: HKLM\\Run", true));
                }
            }
        }
        catch { }

        // Startup Folder
        try
        {
            string startupFolder = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
            if (Directory.Exists(startupFolder))
            {
                foreach (var file in Directory.GetFiles(startupFolder))
                {
                    string name = Path.GetFileName(file);
                    list.Add(new WindowsStartupEntry(name, file, "Folder: shell:startup", true));
                }
            }
        }
        catch { }

        return list;
    }
}
