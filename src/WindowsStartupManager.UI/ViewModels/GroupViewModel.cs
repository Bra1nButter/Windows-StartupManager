using System.Windows;
using System.Windows.Input;
using WindowsStartupManager.Core.Models;

namespace WindowsStartupManager.UI.ViewModels;

public class GroupViewModel : ViewModelBase
{
    private Point _location;
    private Size _size;
    private bool _isSelected;

    public NodeGroup Model { get; }

    public string Id => Model.Id;

    public string Title
    {
        get => Model.Title;
        set
        {
            if (Model.Title != value)
            {
                Model.Title = value;
                OnPropertyChanged();
            }
        }
    }

    public string Description
    {
        get => Model.Description;
        set
        {
            if (Model.Description != value)
            {
                Model.Description = value;
                OnPropertyChanged();
            }
        }
    }

    public bool IsEnabled
    {
        get => Model.IsEnabled;
        set
        {
            if (Model.IsEnabled != value)
            {
                Model.IsEnabled = value;
                OnPropertyChanged();
            }
        }
    }

    private double _expandedHeight = 280;

    public bool IsCollapsed
    {
        get => Model.IsCollapsed;
        set
        {
            if (Model.IsCollapsed != value)
            {
                Model.IsCollapsed = value;
                if (value)
                {
                    _expandedHeight = Size.Height > 50 ? Size.Height : 280;
                    Size = new Size(Size.Width, 38);
                }
                else
                {
                    Size = new Size(Size.Width, _expandedHeight > 50 ? _expandedHeight : 280);
                }
                OnPropertyChanged();
                OnPropertyChanged(nameof(CollapseIcon));
            }
        }
    }

    public string CollapseIcon => IsCollapsed ? "+" : "-";

    public GroupExecutionMode ExecutionMode
    {
        get => Model.ExecutionMode;
        set
        {
            if (Model.ExecutionMode != value)
            {
                Model.ExecutionMode = value;
                OnPropertyChanged();
            }
        }
    }

    public string ColorHex
    {
        get => Model.ColorHex;
        set
        {
            if (Model.ColorHex != value)
            {
                Model.ColorHex = value;
                OnPropertyChanged();
            }
        }
    }

    public int GroupDelayMs
    {
        get => Model.GroupDelayMs;
        set
        {
            if (Model.GroupDelayMs != value)
            {
                Model.GroupDelayMs = value;
                OnPropertyChanged();
            }
        }
    }

    public Point Location
    {
        get => _location;
        set
        {
            if (SetProperty(ref _location, value))
            {
                Model.X = value.X;
                Model.Y = value.Y;
            }
        }
    }

    public Size Size
    {
        get => _size;
        set
        {
            if (SetProperty(ref _size, value))
            {
                Model.Width = value.Width;
                Model.Height = value.Height;
            }
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public ICommand ToggleCollapseCommand { get; }

    public GroupViewModel(NodeGroup model)
    {
        Model = model;
        _location = new Point(model.X, model.Y);
        _size = new Size(model.Width, model.Height);
        ToggleCollapseCommand = new RelayCommand(() => IsCollapsed = !IsCollapsed);
    }
}
