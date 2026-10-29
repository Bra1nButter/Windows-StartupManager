namespace WindowsStartupManager.Core.Models;

/// <summary>
/// A collection of startup nodes, connections, groups, and settings representing a complete startup workflow.
/// </summary>
public class StartupProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name { get; set; } = "Default Profile";

    public string Description { get; set; } = "Standard Windows startup workflow";

    public bool IsDefault { get; set; } = true;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime ModifiedAt { get; set; } = DateTime.UtcNow;

    public LoadSettings LoadSettings { get; set; } = new();

    public List<StartupNode> Nodes { get; set; } = [];

    public List<NodeConnection> Connections { get; set; } = [];

    public List<NodeGroup> Groups { get; set; } = [];

    /// <summary>
    /// Gets the primary entry point node(s) of execution.
    /// If a StartupNodeType.Start node exists and has outgoing connections, execution begins strictly from Start.
    /// Otherwise falls back to nodes with 0 incoming connections.
    /// </summary>
    public IEnumerable<StartupNode> GetRootNodes()
    {
        var startNodes = Nodes.Where(n => n.Type == StartupNodeType.Start).ToList();
        if (startNodes.Count > 0 && Connections.Any(c => startNodes.Any(s => s.Id == c.SourceNodeId)))
        {
            return startNodes;
        }

        var targetNodeIds = new HashSet<string>(Connections.Select(c => c.TargetNodeId));
        var seqGroupIds = Groups.Where(g => g.ExecutionMode == GroupExecutionMode.Sequential).Select(g => g.Id).ToHashSet();
        var nonRootSeqNodeIds = Nodes
            .Where(n => !string.IsNullOrEmpty(n.GroupId) && seqGroupIds.Contains(n.GroupId!))
            .GroupBy(n => n.GroupId!)
            .SelectMany(g => g.OrderBy(n => n.OrderIndex).ThenBy(n => n.Id, StringComparer.Ordinal).Skip(1))
            .Select(n => n.Id)
            .ToHashSet();

        return Nodes.Where(n => !targetNodeIds.Contains(n.Id) && !nonRootSeqNodeIds.Contains(n.Id));
    }

    public IEnumerable<NodeConnection> GetIncomingConnections(string nodeId)
    {
        return Connections.Where(c => c.TargetNodeId == nodeId);
    }

    public IEnumerable<NodeConnection> GetOutgoingConnections(string nodeId)
    {
        return Connections.Where(c => c.SourceNodeId == nodeId);
    }

    public IEnumerable<StartupNode> GetGroupNodes(string groupId)
    {
        return Nodes.Where(n => n.GroupId == groupId);
    }
}