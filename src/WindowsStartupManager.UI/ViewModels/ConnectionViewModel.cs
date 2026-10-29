using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using WindowsStartupManager.Core.Models;

namespace WindowsStartupManager.UI.ViewModels;

public class ConnectionViewModel : ViewModelBase
{
    private bool _isSelected;
    private bool _isVisibleOnCanvas = true;

    public NodeConnection Model { get; }

    public ConnectorViewModel Source { get; }

    public ConnectorViewModel Target { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public bool IsVisibleOnCanvas
    {
        get => _isVisibleOnCanvas;
        set => SetProperty(ref _isVisibleOnCanvas, value);
    }

    public ConnectionViewModel(NodeConnection model, ConnectorViewModel source, ConnectorViewModel target)
    {
        Model = model;
        Source = source;
        Target = target;
        Source.IsConnected = true;
        Target.IsConnected = true;

        Source.Node.PropertyChanged += OnEndpointNodePropertyChanged;
        Target.Node.PropertyChanged += OnEndpointNodePropertyChanged;
        UpdateVisibility();
    }

    private void OnEndpointNodePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NodeViewModel.IsVisibleOnCanvas))
        {
            UpdateVisibility();
        }
    }

    public void UpdateVisibility()
    {
        IsVisibleOnCanvas = Source.Node.IsVisibleOnCanvas && Target.Node.IsVisibleOnCanvas;
    }
}

public class PendingConnectionViewModel : ViewModelBase
{
    private ConnectorViewModel? _source;
    private object? _target;
    private Point _targetLocation;
    private bool _isVisible;
    private readonly Action<ConnectorViewModel?, ConnectorViewModel?>? _onCompleted;

    public ConnectorViewModel? Source
    {
        get => _source;
        set => SetProperty(ref _source, value);
    }

    public object? Target
    {
        get => _target;
        set => SetProperty(ref _target, value);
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

    public ICommand StartCommand { get; }
    public ICommand FinishCommand { get; }

    public PendingConnectionViewModel(Action<ConnectorViewModel?, ConnectorViewModel?>? onCompleted = null)
    {
        _onCompleted = onCompleted;
        StartCommand = new RelayCommand(param =>
        {
            if (param is ConnectorViewModel src)
            {
                Source = src;
            }
            IsVisible = true;
        });

        FinishCommand = new RelayCommand(param =>
        {
            var tgt = param as ConnectorViewModel ?? Target as ConnectorViewModel;
            if (Source != null && tgt != null)
            {
                _onCompleted?.Invoke(Source, tgt);
            }
            IsVisible = false;
            Source = null;
            Target = null;
        });
    }
}