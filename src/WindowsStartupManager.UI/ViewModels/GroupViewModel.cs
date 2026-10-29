using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using WindowsStartupManager.Core.Models;

namespace WindowsStartupManager.UI.ViewModels;

public class GroupViewModel : ViewModelBase
{
    private Point _location;
    private Size _size;
    private bool _isSelected;
    private double _expandedHeight = 280;
    private string _collapsedSummaryText = "Пустая папка";

    public NodeGroup Model { get; }

    public ObservableCollection<NodeViewModel> MemberNodes { get; } = [];

    public event EventHandler<Vector>? GroupMoved;
    public event EventHandler? CollapseStateChanged;
    public event EventHandler? GroupSelected;
    public event EventHandler? ConfigurationChanged;
    public event EventHandler? AddNodeRequested;
    public event EventHandler? FitBoundsRequested;
    public event EventHandler? RunGroupRequested;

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
                ConfigurationChanged?.Invoke(this, EventArgs.Empty);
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
                ConfigurationChanged?.Invoke(this, EventArgs.Empty);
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
                ConfigurationChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public bool Throttled
    {
        get => Model.Throttled;
        set
        {
            if (Model.Throttled != value)
            {
                Model.Throttled = value;
                OnPropertyChanged();
                ConfigurationChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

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
                    _expandedHeight = Size.Height > 90 ? Size.Height : 280;
                    Size = new Size(Size.Width, 74);
                }
                else
                {
                    Size = new Size(Size.Width, _expandedHeight > 90 ? _expandedHeight : 280);
                }
                OnPropertyChanged();
                OnPropertyChanged(nameof(CollapseIcon));
                CollapseStateChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public string CollapseIcon => IsCollapsed ? "➕" : "➖";

    public GroupExecutionMode ExecutionMode
    {
        get => Model.ExecutionMode;
        set
        {
            if (Model.ExecutionMode != value)
            {
                Model.ExecutionMode = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ModeBadgeText));
                ConfigurationChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public string ModeBadgeText => ExecutionMode == GroupExecutionMode.Sequential ? "Последовательно" : "Параллельно";

    public string ColorHex
    {
        get => Model.ColorHex;
        set
        {
            if (Model.ColorHex != value)
            {
                Model.ColorHex = value;
                OnPropertyChanged();
                ConfigurationChanged?.Invoke(this, EventArgs.Empty);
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
                Model.GroupDelayMs = Math.Max(0, value);
                OnPropertyChanged();
                ConfigurationChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public Point Location
    {
        get => _location;
        set
        {
            var old = _location;
            if (SetProperty(ref _location, value))
            {
                Model.X = value.X;
                Model.Y = value.Y;
                var delta = value - old;
                if (Math.Abs(delta.X) > 0.01 || Math.Abs(delta.Y) > 0.01)
                {
                    GroupMoved?.Invoke(this, delta);
                }
            }
        }
    }

    public void SetLocationDirect(Point newLocation)
    {
        if (SetProperty(ref _location, newLocation, nameof(Location)))
        {
            Model.X = newLocation.X;
            Model.Y = newLocation.Y;
        }
    }

    public Size Size
    {
        get => _size;
        set
        {
            double w = Math.Max(280, Math.Round(value.Width));
            double h = Math.Max(70, Math.Round(value.Height));
            var normalized = new Size(w, h);
            if (SetProperty(ref _size, normalized))
            {
                Model.Width = w;
                Model.Height = h;
                if (!IsCollapsed && h > 90)
                {
                    _expandedHeight = h;
                }
                OnPropertyChanged(nameof(Width));
                OnPropertyChanged(nameof(Height));
            }
        }
    }

    public double Width
    {
        get => _size.Width;
        set => Size = new Size(value, _size.Height);
    }

    public double Height
    {
        get => _size.Height;
        set => Size = new Size(_size.Width, value);
    }

    /// <summary>
    /// Ignored setter so Nodify ItemContainer.ActualSize never overwrites our explicit folder Size!
    /// </summary>
    public Size RenderedSize
    {
        get => _size;
        set { }
    }

    public bool IsVisibleOnCanvas => true;
    public int ZIndex => -10;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value) && value)
            {
                GroupSelected?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public string MemberCountText => $"{MemberNodes.Count} узл.";

    public string CollapsedSummaryText
    {
        get => _collapsedSummaryText;
        private set => SetProperty(ref _collapsedSummaryText, value);
    }

    public void UpdateMembers(IEnumerable<NodeViewModel> nodes)
    {
        MemberNodes.Clear();
        foreach (var n in nodes)
        {
            MemberNodes.Add(n);
        }
        OnPropertyChanged(nameof(MemberCountText));
        CollapsedSummaryText = MemberNodes.Count == 0
            ? "Папка пуста (перетащите сюда узлы или нажмите '+ Узел')"
            : "Свернуто: " + string.Join(" → ", MemberNodes.OrderBy(n => n.OrderIndex).Select(n => n.Title));
    }

    public bool ContainsPoint(Point pt)
    {
        double h = IsCollapsed ? _expandedHeight : Size.Height;
        return pt.X >= Location.X && pt.X <= Location.X + Size.Width &&
               pt.Y >= Location.Y && pt.Y <= Location.Y + h;
    }

    public ICommand ToggleCollapseCommand { get; }
    public ICommand SelectGroupCommand { get; }
    public ICommand AddNodeToGroupCommand { get; }
    public ICommand FitGroupBoundsCommand { get; }
    public ICommand RunGroupNodesCommand { get; }
    public ICommand SetColorPresetCommand { get; }

    public GroupViewModel(NodeGroup model)
    {
        Model = model;
        _location = new Point(model.X, model.Y);
        _size = new Size(Math.Max(320, model.Width), Math.Max(74, model.Height));
        _expandedHeight = model.Height > 90 ? model.Height : 280;

        ToggleCollapseCommand = new RelayCommand(() => IsCollapsed = !IsCollapsed);
        SelectGroupCommand = new RelayCommand(() => IsSelected = true);
        AddNodeToGroupCommand = new RelayCommand(() => AddNodeRequested?.Invoke(this, EventArgs.Empty));
        FitGroupBoundsCommand = new RelayCommand(() => FitBoundsRequested?.Invoke(this, EventArgs.Empty));
        RunGroupNodesCommand = new RelayCommand(() => RunGroupRequested?.Invoke(this, EventArgs.Empty));
        SetColorPresetCommand = new RelayCommand(p =>
        {
            if (p is string hex && !string.IsNullOrWhiteSpace(hex))
            {
                ColorHex = hex;
            }
        });
    }
}