using System.Diagnostics;
using System.IO;
using System.Text;
using WindowsStartupManager.Core.Models;

namespace WindowsStartupManager.Core.Services;

public record ProcessRunResult(int ExitCode, string StandardOutput, string StandardError, long ElapsedMilliseconds);

public interface IProcessRunner
{
    Task<ProcessRunResult> RunProcessAsync(
        string executable,
        string arguments,
        string? workingDirectory = null,
        bool runAsAdmin = false,
        ProcessWindowMode windowMode = ProcessWindowMode.Normal,
        bool waitForExit = true,
        int timeoutSeconds = 60,
        CancellationToken cancellationToken = default);
}

public class WindowsProcessRunner : IProcessRunner
{
    public async Task<ProcessRunResult> RunProcessAsync(
        string executable,
        string arguments,
        string? workingDirectory = null,
        bool runAsAdmin = false,
        ProcessWindowMode windowMode = ProcessWindowMode.Normal,
        bool waitForExit = true,
        int timeoutSeconds = 60,
        CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();

        string expandedExe = Environment.ExpandEnvironmentVariables(executable.Trim()).Trim('"');
        string expandedArgs = Environment.ExpandEnvironmentVariables(arguments ?? string.Empty);
        string? expandedDir = string.IsNullOrWhiteSpace(workingDirectory)
            ? null
            : Environment.ExpandEnvironmentVariables(workingDirectory.Trim());

        if (string.IsNullOrWhiteSpace(expandedDir) || !Directory.Exists(expandedDir))
        {
            if (File.Exists(expandedExe))
            {
                expandedDir = Path.GetDirectoryName(expandedExe);
            }
        }

        // Automatically wrap .ps1 scripts in powershell.exe so they can be launched reliably
        if (expandedExe.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase))
        {
            expandedArgs = $"-NoProfile -ExecutionPolicy Bypass -File \"{expandedExe}\" {expandedArgs}".Trim();
            expandedExe = "powershell.exe";
        }

        bool redirectStreams = !runAsAdmin && waitForExit && windowMode == ProcessWindowMode.Hidden;

        var startInfo = new ProcessStartInfo
        {
            FileName = expandedExe,
            Arguments = expandedArgs,
            WorkingDirectory = expandedDir ?? string.Empty,
            UseShellExecute = runAsAdmin,
            CreateNoWindow = windowMode == ProcessWindowMode.Hidden,
            RedirectStandardOutput = redirectStreams,
            RedirectStandardError = redirectStreams
        };

        if (runAsAdmin)
        {
            startInfo.Verb = "runas";
        }

        startInfo.WindowStyle = windowMode switch
        {
            ProcessWindowMode.Hidden => ProcessWindowStyle.Hidden,
            ProcessWindowMode.Minimized => ProcessWindowStyle.Minimized,
            ProcessWindowMode.Maximized => ProcessWindowStyle.Maximized,
            _ => ProcessWindowStyle.Normal
        };

        using var process = new Process { StartInfo = startInfo };

        if (redirectStreams)
        {
            process.OutputDataReceived += (_, e) => { if (e.Data != null) stdout.AppendLine(e.Data); };
            process.ErrorDataReceived += (_, e) => { if (e.Data != null) stderr.AppendLine(e.Data); };
        }

        process.Start();

        if (!waitForExit)
        {
            sw.Stop();
            return new ProcessRunResult(0, "Process started in background", string.Empty, sw.ElapsedMilliseconds);
        }

        if (redirectStreams)
        {
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }

        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(1, timeoutSeconds)));
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

        try
        {
            await process.WaitForExitAsync(linkedCts.Token).ConfigureAwait(false);
            if (redirectStreams)
            {
                // Ensure async output handlers flush completely
                process.WaitForExit();
            }
            sw.Stop();
            return new ProcessRunResult(process.ExitCode, stdout.ToString(), stderr.ToString(), sw.ElapsedMilliseconds);
        }
        catch (OperationCanceledException)
        {
            sw.Stop();
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
            }

            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            return new ProcessRunResult(-1, stdout.ToString(), $"Process timed out after {timeoutSeconds}s", sw.ElapsedMilliseconds);
        }
    }
}