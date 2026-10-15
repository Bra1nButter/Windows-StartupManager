namespace WindowsStartupManager.Core.Models;

public enum LogLevel
{
    Debug = 0,
    Info = 1,
    Warning = 2,
    Error = 3
}

public class ExecutionLogEntry
{
    public DateTime Timestamp { get; set; } = DateTime.Now;

    public string? NodeId { get; set; }

    public string? NodeTitle { get; set; }

    public LogLevel Level { get; set; } = LogLevel.Info;

    public string Message { get; set; } = string.Empty;

    public override string ToString()
    {
        var prefix = NodeTitle != null ? $"[{NodeTitle}] " : string.Empty;
        return $"[{Timestamp:HH:mm:ss.fff}] [{Level.ToString().ToUpperInvariant()}] {prefix}{Message}";
    }
}

public class NodeExecutionResult
{
    public string NodeId { get; set; } = string.Empty;

    public bool IsSuccess { get; set; } = true;

    public NodeExecutionState State { get; set; } = NodeExecutionState.Succeeded;

    public string? OutputPort { get; set; } = "Output";

    public string? Message { get; set; }

    public int ExitCode { get; set; } = 0;

    public long DurationMilliseconds { get; set; } = 0;

    /// <summary>
    /// For loop nodes: indicates whether to continue the loop.
    /// </summary>
    public bool ContinueLoop { get; set; } = false;

    public static NodeExecutionResult Success(string nodeId, string outputPort = "Output", string? message = null, long duration = 0)
    {
        return new NodeExecutionResult
        {
            NodeId = nodeId,
            IsSuccess = true,
            State = NodeExecutionState.Succeeded,
            OutputPort = outputPort,
            Message = message,
            DurationMilliseconds = duration
        };
    }

    public static NodeExecutionResult Failure(string nodeId, string? message = null, int exitCode = -1, long duration = 0)
    {
        return new NodeExecutionResult
        {
            NodeId = nodeId,
            IsSuccess = false,
            State = NodeExecutionState.Failed,
            OutputPort = "Failure",
            Message = message,
            ExitCode = exitCode,
            DurationMilliseconds = duration
        };
    }

    public static NodeExecutionResult Skipped(string nodeId, string? message = null)
    {
        return new NodeExecutionResult
        {
            NodeId = nodeId,
            IsSuccess = true,
            State = NodeExecutionState.Skipped,
            OutputPort = null,
            Message = message
        };
    }
}
