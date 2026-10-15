namespace WindowsStartupManager.Core.Models;

/// <summary>
/// A collapsible and manageable group of nodes that acts like a higher-level composite node.
/// </summary>
public class NodeGroup
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Title { get; set; } = "Group";

    public string Description { get; set; } = string.Empty;

    public double X { get; set; } = 100;

    public double Y { get; set; } = 100;

    public double Width { get; set; } = 400;

    public double Height { get; set; } = 300;

    public bool IsCollapsed { get; set; } = false;

    public bool IsEnabled { get; set; } = true;

    public GroupExecutionMode ExecutionMode { get; set; } = GroupExecutionMode.Parallel;

    public string ColorHex { get; set; } = "#2563EB";

    /// <summary>
    /// Delay before running child nodes of this group (ms).
    /// </summary>
    public int GroupDelayMs { get; set; } = 0;

    /// <summary>
    /// If true, applies group-specific load limit.
    /// </summary>
    public bool Throttled { get; set; } = false;
}
