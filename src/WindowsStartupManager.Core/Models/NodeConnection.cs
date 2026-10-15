using System.Text.Json.Serialization;

namespace WindowsStartupManager.Core.Models;

/// <summary>
/// Directed connection between an output port of a source node and an input port of a target node.
/// </summary>
public class NodeConnection
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string SourceNodeId { get; set; } = string.Empty;

    public string SourcePort { get; set; } = "Output";

    public string TargetNodeId { get; set; } = string.Empty;

    public string TargetPort { get; set; } = "Input";

    public NodeConnection()
    {
    }

    public NodeConnection(string sourceNodeId, string targetNodeId, string sourcePort = "Output", string targetPort = "Input")
    {
        SourceNodeId = sourceNodeId;
        TargetNodeId = targetNodeId;
        SourcePort = sourcePort;
        TargetPort = targetPort;
    }
}
