namespace WindowsStartupManager.Core.Models;

/// <summary>
/// Type of startup workflow node.
/// </summary>
public enum StartupNodeType
{
    /// <summary>Executes an application, process, or script.</summary>
    Process = 0,

    /// <summary>Pauses execution for a specified duration.</summary>
    Delay = 1,

    /// <summary>Sends a notification to Windows Action Center.</summary>
    Notification = 2,

    /// <summary>Evaluates a condition and branches to True or False outputs.</summary>
    Condition = 3,

    /// <summary>Executes a loop (for count, while condition, retry).</summary>
    Loop = 4,

    /// <summary>Waits until system load (CPU/RAM) is below safe threshold.</summary>
    LoadGuard = 5,

    /// <summary>Logical gate combining signals (AND / OR / NOT).</summary>
    Gate = 6,

    /// <summary>User confirmation prompt with timeout.</summary>
    UserPrompt = 7,

    /// <summary>Single system entry point node from which startup sequences originate.</summary>
    Start = 8
}

/// <summary>
/// Policy for multiple incoming connections to a node.
/// </summary>
public enum MultiInputMode
{
    /// <summary>Wait for ALL incoming predecessor nodes to complete (AND logic).</summary>
    WaitAll = 0,

    /// <summary>Trigger immediately when ANY incoming predecessor completes (OR logic).</summary>
    WaitAny = 1
}

/// <summary>
/// Condition criteria for branching logic.
/// </summary>
public enum ConditionType
{
    /// <summary>Check if a specific process is currently running.</summary>
    ProcessRunning = 0,

    /// <summary>Check if a file or directory exists.</summary>
    PathExists = 1,

    /// <summary>Check if Internet connection is reachable.</summary>
    InternetAvailable = 2,

    /// <summary>Check if current CPU load is below a threshold.</summary>
    CpuBelow = 3,

    /// <summary>Check if available RAM is above a threshold (MB).</summary>
    RamAvailableAbove = 4,

    /// <summary>Check previous process exit code == 0.</summary>
    ExitCodeSuccess = 5,

    /// <summary>Check environment variable value.</summary>
    EnvironmentVariable = 6,

    /// <summary>Check current day of week / time window.</summary>
    DayOfWeek = 7
}

/// <summary>
/// Type of loop execution.
/// </summary>
public enum LoopType
{
    /// <summary>Repeat loop body for a fixed number of iterations.</summary>
    ForCount = 0,

    /// <summary>Repeat loop body while condition holds true.</summary>
    WhileCondition = 1,

    /// <summary>Retry action until success or max retries reached.</summary>
    RetryUntilSuccess = 2
}

/// <summary>
/// Current runtime execution state of a node.
/// </summary>
public enum NodeExecutionState
{
    Idle = 0,
    WaitingDependencies = 1,
    Running = 2,
    Succeeded = 3,
    Failed = 4,
    Skipped = 5,
    Paused = 6
}

/// <summary>
/// Severity level of notification.
/// </summary>
public enum NotificationSeverity
{
    Info = 0,
    Success = 1,
    Warning = 2,
    Error = 3
}

/// <summary>
/// Process window display mode.
/// </summary>
public enum ProcessWindowMode
{
    Normal = 0,
    Hidden = 1,
    Minimized = 2,
    Maximized = 3
}

/// <summary>
/// Gate logic for combining multiple input signals.
/// </summary>
public enum GateType
{
    And = 0,
    Or = 1,
    Xor = 2,
    Not = 3
}

/// <summary>
/// Execution mode for a node group.
/// </summary>
public enum GroupExecutionMode
{
    Sequential = 0,
    Parallel = 1
}