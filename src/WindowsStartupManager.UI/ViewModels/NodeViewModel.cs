using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using WindowsStartupManager.Core.Models;

namespace WindowsStartupManager.UI.ViewModels;

public class NodeViewModel : ViewModelBase
{
    private Point _location;
    private bool _isSelected;

    public StartupNode Model { get; }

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

    public StartupNodeType Type
    {
        get => Model.Type;
        set
        {
            if (Model.Type != value)
            {
                Model.Type = value;
                OnPropertyChanged();
                RebuildPorts();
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

    public string? GroupId
    {
        get => Model.GroupId;
        set
        {
            if (Model.GroupId != value)
            {
                Model.GroupId = value;
                OnPropertyChanged();
            }
        }
    }

    public MultiInputMode MultiInputMode
    {
        get => Model.MultiInputMode;
        set
        {
            if (Model.MultiInputMode != value)
            {
                Model.MultiInputMode = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(MultiInputBadge));
            }
        }
    }

    public string MultiInputBadge => MultiInputMode == MultiInputMode.WaitAll ? "AND (Все входы)" : "OR (Любой вход)";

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

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public NodeExecutionState ExecutionState
    {
        get => Model.ExecutionState;
        set
        {
            if (Model.ExecutionState != value)
            {
                Model.ExecutionState = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(StateText));
            }
        }
    }

    public string StateText => ExecutionState switch
    {
        NodeExecutionState.Idle => "Ожидание",
        NodeExecutionState.WaitingDependencies => "Ждет условий",
        NodeExecutionState.Running => "Выполняется...",
        NodeExecutionState.Succeeded => "Успешно",
        NodeExecutionState.Failed => "Ошибка",
        NodeExecutionState.Skipped => "Пропущен",
        NodeExecutionState.Paused => "Пауза",
        _ => string.Empty
    };

    public string? LastError
    {
        get => Model.LastError;
        set
        {
            if (Model.LastError != value)
            {
                Model.LastError = value;
                OnPropertyChanged();
            }
        }
    }

    public long ExecutionDurationMs
    {
        get => Model.ExecutionDurationMs;
        set
        {
            if (Model.ExecutionDurationMs != value)
            {
                Model.ExecutionDurationMs = value;
                OnPropertyChanged();
            }
        }
    }

    public int CurrentIteration
    {
        get => Model.CurrentIteration;
        set
        {
            if (Model.CurrentIteration != value)
            {
                Model.CurrentIteration = value;
                OnPropertyChanged();
            }
        }
    }

    public ObservableCollection<ConnectorViewModel> InputConnectors { get; } = [];
    public ObservableCollection<ConnectorViewModel> OutputConnectors { get; } = [];

    public ICommand AddInputCommand { get; }
    public ICommand RemoveInputCommand { get; }

    public NodeViewModel(StartupNode model)
    {
        Model = model;
        _location = new Point(model.X, model.Y);

        AddInputCommand = new RelayCommand(AddInputPort);
        RemoveInputCommand = new RelayCommand(RemoveInputPort, () => InputConnectors.Count > 1);

        RebuildPorts();
    }

    public void AddInputPort()
    {
        int index = InputConnectors.Count + 1;
        string portName = $"Input_{index}";
        InputConnectors.Add(new ConnectorViewModel(this, portName, $"Вход {index}", isInput: true));
        (RemoveInputCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }

    public void RemoveInputPort()
    {
        if (InputConnectors.Count > 1)
        {
            InputConnectors.RemoveAt(InputConnectors.Count - 1);
            (RemoveInputCommand as RelayCommand)?.RaiseCanExecuteChanged();
        }
    }

    public void RebuildPorts()
    {
        InputConnectors.Clear();
        OutputConnectors.Clear();

        // Default primary input
        InputConnectors.Add(new ConnectorViewModel(this, "Input", "Вход (Сигнал)", isInput: true));

        // Output ports depend on node type
        switch (Model.Type)
        {
            case StartupNodeType.Condition:
                OutputConnectors.Add(new ConnectorViewModel(this, "True", "Да (True)", isInput: false));
                OutputConnectors.Add(new ConnectorViewModel(this, "False", "Нет (False)", isInput: false));
                break;

            case StartupNodeType.Loop:
                OutputConnectors.Add(new ConnectorViewModel(this, "LoopBody", "Тело цикла (Итерация)", isInput: false));
                OutputConnectors.Add(new ConnectorViewModel(this, "Completed", "Завершен (Готово)", isInput: false));
                break;

            default:
                OutputConnectors.Add(new ConnectorViewModel(this, "Output", "Выход (Готово)", isInput: false));
                OutputConnectors.Add(new ConnectorViewModel(this, "Failure", "Сбой (Ошибка)", isInput: false));
                break;
        }
    }

    public ConnectorViewModel? FindInputConnector(string portName)
    {
        return InputConnectors.FirstOrDefault(c => string.Equals(c.PortName, portName, StringComparison.OrdinalIgnoreCase))
            ?? InputConnectors.FirstOrDefault();
    }

    public ConnectorViewModel? FindOutputConnector(string portName)
    {
        return OutputConnectors.FirstOrDefault(c => string.Equals(c.PortName, portName, StringComparison.OrdinalIgnoreCase))
            ?? OutputConnectors.FirstOrDefault();
    }
}
