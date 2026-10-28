using System.Diagnostics;
using System.Text;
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
                string xmlTitle = System.Security.SecurityElement.Escape(title) ?? string.Empty;
                string xmlMessage = System.Security.SecurityElement.Escape(message) ?? string.Empty;

                string psScript = BuildPowerShellScript(xmlTitle, xmlMessage, silent);
                byte[] scriptBytes = Encoding.Unicode.GetBytes(psScript);
                string encoded = Convert.ToBase64String(scriptBytes);

                var startInfo = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -ExecutionPolicy Bypass -EncodedCommand {encoded}",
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
        string audioTag = silent ? "<audio silent=\"true\" />" : string.Empty;
        var sb = new StringBuilder();
        sb.AppendLine("[Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime] | Out-Null");
        sb.AppendLine("[Windows.Data.Xml.Dom.XmlDocument, Windows.Data.Xml.Dom.XmlDocument, ContentType = WindowsRuntime] | Out-Null");
        sb.AppendLine("$template = \"<toast duration='short'><visual><binding template='ToastGeneric'><text>" + xmlTitle + "</text><text>" + xmlMessage + "</text></binding></visual>" + audioTag + "</toast>\"");
        sb.AppendLine("$xml = New-Object Windows.Data.Xml.Dom.XmlDocument");
        sb.AppendLine("$xml.LoadXml($template)");
        sb.AppendLine("$toast = [Windows.UI.Notifications.ToastNotification]::new($xml)");
        sb.Append("[Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier(\"WindowsStartupManager\").Show($toast)");
        return sb.ToString();
    }
}