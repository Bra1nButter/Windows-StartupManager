using System.Text.Json.Serialization;

namespace WindowsStartupManager.Core.Models;

/// <summary>
/// Represents a node in the startup execution graph.
/// </summary>
public class StartupNode
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Title { get; set; } = "New Node";

    public string Description { get; set; } = string.Empty;

    public StartupNodeType Type { get; set; } = StartupNodeType.Process;

    public bool IsEnabled { get; set; } = true;

    /// <summary>
    /// ID of parent group, if node is contained inside a group.
    /// </summary>
    public string? GroupId { get; set; }

    /// <summary>
    /// Canvas X position.
    /// </summary>
    public double X { get; set; } = 100;

    /// <summary>
    /// Canvas Y position.
    /// </summary>
    public double Y { get; set; } = 100;

    /// <summary>
    /// Strategy for resolving multiple incoming connections (WaitAll = AND, WaitAny = OR).
    /// </summary>
    public MultiInputMode MultiInputMode { get; set; } = MultiInputMode.WaitAll;

    /// <summary>
    /// Number of input pins configured on this node.
    /// </summary>
    public int InputPortCount { get; set; } = 1;

    /// <summary>
    /// Linear order index for table/list sequence view.
    /// </summary>
    public int OrderIndex { get; set; } = 0;

    #region Process Configuration
    public string ExecutablePath { get; set; } = string.Empty;
    public string Arguments { get; set; } = string.Empty;
    public string WorkingDirectory { get; set; } = string.Empty;
    public bool RunAsAdmin { get; set; } = false;
    public ProcessWindowMode WindowMode { get; set; } = ProcessWindowMode.Normal;
    public bool WaitForExit { get; set; } = false;
    public int TimeoutSeconds { get; set; } = 60;
    public int ExpectedExitCode { get; set; } = 0;
    public bool FailGraphOnError { get; set; } = false;
    #endregion

    #region Delay Configuration
    public int DelayMilliseconds { get; set; } = 1000;
    #endregion

    #region Notification Configuration
    public string NotificationTitle { get; set; } = "Startup Notification";
    public string NotificationMessage { get; set; } = "Startup task executed.";
    public NotificationSeverity NotificationSeverity { get; set; } = NotificationSeverity.Info;
    public bool NotificationSilent { get; set; } = false;
    #endregion

    #region Condition Configuration
    public ConditionType ConditionType { get; set; } = ConditionType.ProcessRunning;
    public string ConditionTarget { get; set; } = string.Empty;
    public string ConditionValue { get; set; } = string.Empty;
    public bool InvertCondition { get; set; } = false;
    #endregion

    #region Loop Configuration
    public LoopType LoopType { get; set; } = LoopType.ForCount;
    public int LoopMaxIterations { get; set; } = 5;
    public int LoopDelayMs { get; set; } = 1000;
    public bool LoopBreakOnSuccess { get; set; } = true;
    #endregion

    #region Load Guard Configuration
    public double MaxCpuPercent { get; set; } = 80.0;
    public long MinRamMb { get; set; } = 512;
    public int CooldownWaitSeconds { get; set; } = 30;
    #endregion

    #region Gate Configuration
    public GateType GateType { get; set; } = GateType.And;
    #endregion

    #region User Prompt Configuration
    public string PromptQuestion { get; set; } = "Execute this startup action?";
    public int PromptTimeoutSeconds { get; set; } = 15;
    public bool PromptDefaultAccept { get; set; } = true;
    #endregion

    #region Runtime State (Non-persisted or transient)
    [JsonIgnore]
    public NodeExecutionState ExecutionState { get; set; } = NodeExecutionState.Idle;

    [JsonIgnore]
    public string? LastError { get; set; }

    [JsonIgnore]
    public long ExecutionDurationMs { get; set; } = 0;

    [JsonIgnore]
    public int CurrentIteration { get; set; } = 0;

    [JsonIgnore]
    public string? LastOutput { get; set; }
    #endregion

    public StartupNode Clone()
    {
        var copy = (StartupNode)MemberwiseClone();
        copy.Id = Guid.NewGuid().ToString("N");
        copy.ExecutionState = NodeExecutionState.Idle;
        copy.LastError = null;
        copy.ExecutionDurationMs = 0;
        copy.CurrentIteration = 0;
        copy.LastOutput = null;
        return copy;
    }
}