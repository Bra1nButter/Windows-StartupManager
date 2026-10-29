using System.Diagnostics;
using System.Text;
using Microsoft.Win32;
using WindowsStartupManager.Core.Models;

namespace WindowsStartupManager.Core.Services;

public interface INotificationService
{
    event EventHandler<ExecutionLogEntry>? NotificationSent;
    Task<bool> SendNotificationAsync(string title, string message, NotificationSeverity severity = NotificationSeverity.Info, bool silent = false, CancellationToken cancellationToken = default);
}

public class WindowsActionCenterNotificationService : INotificationService
{
    private const string AppUserModelId = "WindowsStartupManager.App";
    private const string AppDisplayName = "Windows Startup Manager";

    public event EventHandler<ExecutionLogEntry>? NotificationSent;

    private static void EnsureAppIdRegisteredInCurrentUser()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\AppUserModelId\{AppUserModelId}", true);
            key?.SetValue("DisplayName", AppDisplayName, RegistryValueKind.String);
        }
        catch
        {
            // Ignore registry errors in restricted environments
        }
    }

    public async Task<bool> SendNotificationAsync(
        string title,
        string message,
        NotificationSeverity severity = NotificationSeverity.Info,
        bool silent = false,
        CancellationToken cancellationToken = default)
    {
        string safeTitle = string.IsNullOrWhiteSpace(title) ? AppDisplayName : title;
        string safeMessage = string.IsNullOrWhiteSpace(message) ? "Задача автозапуска выполнена." : message;

        NotificationSent?.Invoke(this, new ExecutionLogEntry
        {
            Level = severity switch
            {
                NotificationSeverity.Error => LogLevel.Error,
                NotificationSeverity.Warning => LogLevel.Warning,
                _ => LogLevel.Info
            },
            Message = $"Action Center Toast: [{safeTitle}] {safeMessage}"
        });

        return await Task.Run(() =>
        {
            try
            {
                EnsureAppIdRegisteredInCurrentUser();

                string xmlTitle = System.Security.SecurityElement.Escape(safeTitle) ?? string.Empty;
                string xmlMessage = System.Security.SecurityElement.Escape(safeMessage) ?? string.Empty;

                string psScript = BuildPowerShellScript(xmlTitle, xmlMessage, silent);
                byte[] scriptBytes = Encoding.Unicode.GetBytes(psScript);
                string encoded = Convert.ToBase64String(scriptBytes);

                var startInfo = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}",
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden
                };

                using var proc = Process.Start(startInfo);
                if (proc != null)
                {
                    bool finished = proc.WaitForExit(5000);
                    if (!finished)
                    {
                        try { proc.Kill(); } catch { }
                    }
                    return proc.ExitCode == 0;
                }
                return false;
            }
            catch
            {
                return false;
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    internal static string BuildPowerShellScript(string xmlTitle, string xmlMessage, bool silent)
    {
        string audioTag = silent ? "<audio silent=\"true\" />" : "<audio src=\"ms-winsoundevent:Notification.Default\" />";
        string toastXml = $"<toast duration=\"short\"><visual><binding template=\"ToastGeneric\"><text>{xmlTitle}</text><text>{xmlMessage}</text></binding></visual>{audioTag}</toast>";
        string xmlBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(toastXml));

        var sb = new StringBuilder();
        sb.AppendLine("$ErrorActionPreference = 'Stop'");
        sb.AppendLine($"$appId = '{AppUserModelId}'");
        sb.AppendLine("$regPath = \"HKCU:\\Software\\Classes\\AppUserModelId\\$appId\"");
        sb.AppendLine("if (-not (Test-Path $regPath)) { New-Item -Path $regPath -Force | Out-Null }");
        sb.AppendLine($"Set-ItemProperty -Path $regPath -Name 'DisplayName' -Value '{AppDisplayName}' -Force | Out-Null");
        sb.AppendLine("[Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime] | Out-Null");
        sb.AppendLine("[Windows.Data.Xml.Dom.XmlDocument, Windows.Data.Xml.Dom.XmlDocument, ContentType = WindowsRuntime] | Out-Null");
        sb.AppendLine($"$rawXml = [System.Text.Encoding]::UTF8.GetString([System.Convert]::FromBase64String('{xmlBase64}'))");
        sb.AppendLine("$ doc = New-Object Windows.Data.Xml.Dom.XmlDocument".Replace("$ doc", "$doc"));
        sb.AppendLine("$doc.LoadXml($rawXml)");
        sb.AppendLine("$toast = New-Object Windows.UI.Notifications.ToastNotification $doc");
        sb.AppendLine("[Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier($appId).Show($toast)");
        sb.Append($"# Payload: ToastGeneric {audioTag}");
        return sb.ToString();
    }
}