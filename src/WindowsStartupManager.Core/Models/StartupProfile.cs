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
    /// Gets all nodes that have no incoming connections (roots of execution).
    /// </summary>
    public IEnumerable<StartupNode> GetRootNodes()
    {
        var targetNodeIds = new HashSet<string>(Connections.Select(c => c.TargetNodeId));
        return Nodes.Where(n => !targetNodeIds.Contains(n.Id));
    }

    /// <summary>
    /// Gets all incoming connections for a specific node.
    /// </summary>
    public IEnumerable<NodeConnection> GetIncomingConnections(string nodeId)
    {
        return Connections.Where(c => c.TargetNodeId == nodeId);
    }

    /// <summary>
    /// Gets all outgoing connections from a specific node.
    /// </summary>
    public IEnumerable<NodeConnection> GetOutgoingConnections(string nodeId)
    {
        return Connections.Where(c => c.SourceNodeId == nodeId);
    }

    /// <summary>
    /// Gets all nodes belonging to a specific group.
    /// </summary>
    public IEnumerable<StartupNode> GetGroupNodes(string groupId)
    {
        return Nodes.Where(n => n.GroupId == groupId);
    }
}
