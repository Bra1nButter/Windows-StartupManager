using System.Diagnostics;
using WindowsStartupManager.Core.Models;

namespace WindowsStartupManager.Core.Services;

public interface INotificationService
{
    event EventHandler<ExecutionLogEntry>? NotificationSent;
    Task<bool> SendNotificationAsync(string title, string message, NotificationSeverity severity = NotificationSeverity.Info, bool silent = false, CancellationToken cancellationToken = default);
}

public class WindowsActionCenterNotificationService : INotificationService
{
    public event EventHandler<ExecutionLogEntry>? NotificationSent;

    public async Task<bool> SendNotificationAsync(
        string title, 
        string message, 
        NotificationSeverity severity = NotificationSeverity.Info, 
        bool silent = false, 
        CancellationToken cancellationToken = default)
    {
        NotificationSent?.Invoke(this, new ExecutionLogEntry
        {
            Level = severity switch
            {
                NotificationSeverity.Error => LogLevel.Error,
                NotificationSeverity.Warning => LogLevel.Warning,
                _ => LogLevel.Info
            },
            Message = $"Action Center Toast: [{title}] {message}"
        });

        return await Task.Run(() =>
        {
            try
            {
                // Escape strings for PowerShell script
                string safeTitle = title.Replace("\"", "`\"").Replace("'", "''");
                string safeMessage = message.Replace("\"", "`\"").Replace("'", "''");

                // Windows PowerShell script to display native Action Center toast
                string psScript = $$"""
                [Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime] | Out-Null
                [Windows.Data.Xml.Dom.XmlDocument, Windows.Data.Xml.Dom.XmlDocument, ContentType = WindowsRuntime] | Out-Null
                $template = @"
                <toast duration="short">
                    <visual>
                        <binding template="ToastGeneric">
                            <text>{{safeTitle}}</text>
                            <text>{{safeMessage}}</text>
                        </binding>
                    </visual>
                    {{(silent ? "<audio silent=\"true\" />" : "")}}
                </toast>
                "@
                $xml = New-Object Windows.Data.Xml.Dom.XmlDocument
                $xml.LoadXml($template)
                $toast = [Windows.UI.Notifications.ToastNotification]::new($xml)
                [Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier("WindowsStartupManager").Show($toast)
                """;

                var startInfo = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -ExecutionPolicy Bypass -Command \"{psScript.Replace("\r\n", " ").Replace("\n", " ")}\"",
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden
                };

                using var proc = Process.Start(startInfo);
                if (proc != null)
                {
                    bool finished = proc.WaitForExit(4000);
                    if (!finished)
                    {
                        proc.Kill();
                    }
                    return true;
                }
                return false;
            }
            catch
            {
                // Fallback: return false if PowerShell toast execution failed
                return false;
            }
        }, cancellationToken).ConfigureAwait(false);
    }
}
