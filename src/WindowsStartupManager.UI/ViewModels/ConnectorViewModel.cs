using System.Windows;

namespace WindowsStartupManager.UI.ViewModels;

public class ConnectorViewModel : ViewModelBase
{
    private Point _anchor;
    private string _title = string.Empty;
    private bool _isConnected;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public NodeViewModel Node { get; }

    public string PortName { get; }

    public string Title
    {
        get => _title;
        set => SetProperty(ref _title, value);
    }

    public bool IsInput { get; }

    public Point Anchor
    {
        get => _anchor;
        set => SetProperty(ref _anchor, value);
    }

    public bool IsConnected
    {
        get => _isConnected;
        set => SetProperty(ref _isConnected, value);
    }

    public ConnectorViewModel(NodeViewModel node, string portName, string title, bool isInput)
    {
        Node = node;
        PortName = portName;
        _title = title;
        IsInput = isInput;
    }
}
