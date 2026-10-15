namespace WindowsStartupManager.Core.Models;

/// <summary>
/// Configuration for system load throttling and concurrency limits during startup.
/// </summary>
public class LoadSettings
{
    /// <summary>
    /// Whether system load throttling is enabled.
    /// </summary>
    public bool EnableLoadThrottling { get; set; } = true;

    /// <summary>
    /// Maximum allowed CPU usage percentage before delaying launches (0 - 100).
    /// </summary>
    public double MaxCpuThresholdPercent { get; set; } = 80.0;

    /// <summary>
    /// Minimum required available RAM in megabytes before launching heavy processes.
    /// </summary>
    public long MinAvailableRamMb { get; set; } = 512;

    /// <summary>
    /// Maximum number of processes running concurrently.
    /// </summary>
    public int MaxConcurrentProcesses { get; set; } = 2;

    /// <summary>
    /// Interval in milliseconds to wait between process launches.
    /// </summary>
    public int StaggerDelayMilliseconds { get; set; } = 1000;

    /// <summary>
    /// Maximum time in seconds to wait for CPU to cool down before launching anyway.
    /// </summary>
    public int MaxCooldownWaitSeconds { get; set; } = 30;

    /// <summary>
    /// Polling interval in milliseconds when checking system load.
    /// </summary>
    public int LoadCheckIntervalMs { get; set; } = 500;
}
