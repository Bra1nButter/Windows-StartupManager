using System.Windows;
using WindowsStartupManager.Core.Models;

namespace WindowsStartupManager.UI.ViewModels;

public class ConnectionViewModel : ViewModelBase
{
    private bool _isSelected;

    public NodeConnection Model { get; }

    public ConnectorViewModel Source { get; }

    public ConnectorViewModel Target { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public ConnectionViewModel(NodeConnection model, ConnectorViewModel source, ConnectorViewModel target)
    {
        Model = model;
        Source = source;
        Target = target;
        Source.IsConnected = true;
        Target.IsConnected = true;
    }
}

public class PendingConnectionViewModel : ViewModelBase
{
    private ConnectorViewModel? _source;
    private Point _targetLocation;
    private bool _isVisible;

    public ConnectorViewModel? Source
    {
        get => _source;
        set => SetProperty(ref _source, value);
    }

    public Point TargetLocation
    {
        get => _targetLocation;
        set => SetProperty(ref _targetLocation, value);
    }

    public bool IsVisible
    {
        get => _isVisible;
        set => SetProperty(ref _isVisible, value);
    }
}
