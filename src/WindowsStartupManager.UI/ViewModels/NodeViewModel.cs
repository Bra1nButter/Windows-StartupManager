using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using WindowsStartupManager.Core.Models;

namespace WindowsStartupManager.UI.ViewModels;

public class NodeViewModel : ViewModelBase
{
    private Point _location;
    private Size _size = new(275, 175);
    private bool _isSelected;
    private bool _isVisibleOnCanvas = true;

    public StartupNode Model { get; }

    public event EventHandler? ConfigurationChanged;
    public event EventHandler? NodeMoved;

    public string Id => Model.Id;

    public bool IsStartNode => Type == StartupNodeType.Start;
    public bool CanModifyInputs => Type != StartupNodeType.Start;

    public string Title
    {
        get => Model.Title;
        set
        {
            if (Model.Title != value)
            {
                Model.Title = value;
                OnPropertyChanged();
                NotifyConfigChanged();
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
                NotifyConfigChanged();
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
                OnPropertyChanged(nameof(TypeDisplayName));
                OnPropertyChanged(nameof(IsStartNode));
                OnPropertyChanged(nameof(CanModifyInputs));
                RebuildPorts();
                NotifyConfigChanged();
            }
        }
    }

    public string TypeDisplayName => Type switch
    {
        StartupNodeType.Start => "Единая точка входа системы",
        StartupNodeType.Process => "Запуск программы / скрипта",
        StartupNodeType.Delay => "Таймер задержки",
        StartupNodeType.Notification => "Уведомление Windows",
        StartupNodeType.Condition => "Логическое условие (If/Else)",
        StartupNodeType.Loop => "Цикл / Повтор",
        StartupNodeType.LoadGuard => "Контроль нагрузки CPU/RAM",
        StartupNodeType.Gate => "Логический шлюз",
        StartupNodeType.UserPrompt => "Диалог подтверждения",
        _ => Type.ToString()
    };

    public bool IsEnabled
    {
        get => Model.IsEnabled;
        set
        {
            if (Model.IsEnabled != value)
            {
                Model.IsEnabled = value;
                OnPropertyChanged();
                NotifyConfigChanged();
            }
        }
    }

    public string? GroupId
    {
        get => string.IsNullOrEmpty(Model.GroupId) ? string.Empty : Model.GroupId;
        set
        {
            string? normalized = string.IsNullOrWhiteSpace(value) ? null : value;
            if (Model.GroupId != normalized)
            {
                Model.GroupId = normalized;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasGroup));
                NotifyConfigChanged();
            }
        }
    }

    public bool HasGroup => !string.IsNullOrWhiteSpace(Model.GroupId);

    public int OrderIndex
    {
        get => Model.OrderIndex;
        set
        {
            if (Model.OrderIndex != value)
            {
                Model.OrderIndex = value;
                OnPropertyChanged();
                NotifyConfigChanged();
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
                NotifyConfigChanged();
            }
        }
    }

    public string MultiInputBadge => Type == StartupNodeType.Start
        ? "СТАРТ ПОТОКА"
        : (MultiInputMode == MultiInputMode.WaitAll ? "AND (Все входы)" : "OR (Любой вход)");

    public Point Location
    {
        get => _location;
        set
        {
            var delta = value - _location;
            if (SetProperty(ref _location, value))
            {
                Model.X = value.X;
                Model.Y = value.Y;
                ShiftConnectorAnchors(delta);
                NodeMoved?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public void SetLocationWithoutAutoGroup(Point newLocation)
    {
        var delta = newLocation - _location;
        if (SetProperty(ref _location, newLocation, nameof(Location)))
        {
            Model.X = newLocation.X;
            Model.Y = newLocation.Y;
            ShiftConnectorAnchors(delta);
        }
    }

    private void ShiftConnectorAnchors(Vector delta)
    {
        if (Math.Abs(delta.X) < 0.01 && Math.Abs(delta.Y) < 0.01) return;
        foreach (var c in InputConnectors)
        {
            if (c.Anchor.X != 0 || c.Anchor.Y != 0)
            {
                c.Anchor = new Point(c.Anchor.X + delta.X, c.Anchor.Y + delta.Y);
            }
        }
        foreach (var c in OutputConnectors)
        {
            if (c.Anchor.X != 0 || c.Anchor.Y != 0)
            {
                c.Anchor = new Point(c.Anchor.X + delta.X, c.Anchor.Y + delta.Y);
            }
        }
    }

    public Size Size
    {
        get => _size;
        set
        {
            if (value.Width > 40 && value.Height > 40)
            {
                SetProperty(ref _size, value);
            }
        }
    }

    public Size RenderedSize
    {
        get => _size;
        set
        {
            if (value.Width > 40 && value.Height > 40)
            {
                Size = value;
            }
        }
    }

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

    public int ZIndex => 10;

    #region Process Properties
    public string ExecutablePath
    {
        get => Model.ExecutablePath;
        set
        {
            if (Model.ExecutablePath != value)
            {
                Model.ExecutablePath = value;
                OnPropertyChanged();
                NotifyConfigChanged();
            }
        }
    }

    public string Arguments
    {
        get => Model.Arguments;
        set
        {
            if (Model.Arguments != value)
            {
                Model.Arguments = value;
                OnPropertyChanged();
                NotifyConfigChanged();
            }
        }
    }

    public string WorkingDirectory
    {
        get => Model.WorkingDirectory;
        set
        {
            if (Model.WorkingDirectory != value)
            {
                Model.WorkingDirectory = value;
                OnPropertyChanged();
                NotifyConfigChanged();
            }
        }
    }

    public bool RunAsAdmin
    {
        get => Model.RunAsAdmin;
        set
        {
            if (Model.RunAsAdmin != value)
            {
                Model.RunAsAdmin = value;
                OnPropertyChanged();
                NotifyConfigChanged();
            }
        }
    }

    public ProcessWindowMode WindowMode
    {
        get => Model.WindowMode;
        set
        {
            if (Model.WindowMode != value)
            {
                Model.WindowMode = value;
                OnPropertyChanged();
                NotifyConfigChanged();
            }
        }
    }

    public bool WaitForExit
    {
        get => Model.WaitForExit;
        set
        {
            if (Model.WaitForExit != value)
            {
                Model.WaitForExit = value;
                OnPropertyChanged();
                NotifyConfigChanged();
            }
        }
    }

    public int TimeoutSeconds
    {
        get => Model.TimeoutSeconds;
        set
        {
            if (Model.TimeoutSeconds != value)
            {
                Model.TimeoutSeconds = Math.Max(1, value);
                OnPropertyChanged();
                NotifyConfigChanged();
            }
        }
    }

    public int ExpectedExitCode
    {
        get => Model.ExpectedExitCode;
        set
        {
            if (Model.ExpectedExitCode != value)
            {
                Model.ExpectedExitCode = value;
                OnPropertyChanged();
                NotifyConfigChanged();
            }
        }
    }

    public bool FailGraphOnError
    {
        get => Model.FailGraphOnError;
        set
        {
            if (Model.FailGraphOnError != value)
            {
                Model.FailGraphOnError = value;
                OnPropertyChanged();
                NotifyConfigChanged();
            }
        }
    }
    #endregion

    #region Delay Properties
    public int DelayMilliseconds
    {
        get => Model.DelayMilliseconds;
        set
        {
            if (Model.DelayMilliseconds != value)
            {
                Model.DelayMilliseconds = Math.Max(0, value);
                OnPropertyChanged();
                NotifyConfigChanged();
            }
        }
    }
    #endregion

    #region Notification Properties
    public string NotificationTitle
    {
        get => Model.NotificationTitle;
        set
        {
            if (Model.NotificationTitle != value)
            {
                Model.NotificationTitle = value;
                OnPropertyChanged();
                NotifyConfigChanged();
            }
        }
    }

    public string NotificationMessage
    {
        get => Model.NotificationMessage;
        set
        {
            if (Model.NotificationMessage != value)
            {
                Model.NotificationMessage = value;
                OnPropertyChanged();
                NotifyConfigChanged();
            }
        }
    }

    public NotificationSeverity NotificationSeverity
    {
        get => Model.NotificationSeverity;
        set
        {
            if (Model.NotificationSeverity != value)
            {
                Model.NotificationSeverity = value;
                OnPropertyChanged();
                NotifyConfigChanged();
            }
        }
    }

    public bool NotificationSilent
    {
        get => Model.NotificationSilent;
        set
        {
            if (Model.NotificationSilent != value)
            {
                Model.NotificationSilent = value;
                OnPropertyChanged();
                NotifyConfigChanged();
            }
        }
    }
    #endregion

    #region Condition Properties
    public ConditionType ConditionType
    {
        get => Model.ConditionType;
        set
        {
            if (Model.ConditionType != value)
            {
                Model.ConditionType = value;
                OnPropertyChanged();
                NotifyConfigChanged();
            }
        }
    }

    public string ConditionTarget
    {
        get => Model.ConditionTarget;
        set
        {
            if (Model.ConditionTarget != value)
            {
                Model.ConditionTarget = value;
                OnPropertyChanged();
                NotifyConfigChanged();
            }
        }
    }

    public string ConditionValue
    {
        get => Model.ConditionValue;
        set
        {
            if (Model.ConditionValue != value)
            {
                Model.ConditionValue = value;
                OnPropertyChanged();
                NotifyConfigChanged();
            }
        }
    }

    public bool InvertCondition
    {
        get => Model.InvertCondition;
        set
        {
            if (Model.InvertCondition != value)
            {
                Model.InvertCondition = value;
                OnPropertyChanged();
                NotifyConfigChanged();
            }
        }
    }
    #endregion

    #region Loop Properties
    public LoopType LoopType
    {
        get => Model.LoopType;
        set
        {
            if (Model.LoopType != value)
            {
                Model.LoopType = value;
                OnPropertyChanged();
                NotifyConfigChanged();
            }
        }
    }

    public int LoopMaxIterations
    {
        get => Model.LoopMaxIterations;
        set
        {
            if (Model.LoopMaxIterations != value)
            {
                Model.LoopMaxIterations = Math.Max(1, value);
                OnPropertyChanged();
                NotifyConfigChanged();
            }
        }
    }

    public int LoopDelayMs
    {
        get => Model.LoopDelayMs;
        set
        {
            if (Model.LoopDelayMs != value)
            {
                Model.LoopDelayMs = Math.Max(0, value);
                OnPropertyChanged();
                NotifyConfigChanged();
            }
        }
    }

    public bool LoopBreakOnSuccess
    {
        get => Model.LoopBreakOnSuccess;
        set
        {
            if (Model.LoopBreakOnSuccess != value)
            {
                Model.LoopBreakOnSuccess = value;
                OnPropertyChanged();
                NotifyConfigChanged();
            }
        }
    }
    #endregion

    #region LoadGuard Properties
    public double MaxCpuPercent
    {
        get => Model.MaxCpuPercent;
        set
        {
            if (Math.Abs(Model.MaxCpuPercent - value) > 0.01)
            {
                Model.MaxCpuPercent = Math.Clamp(value, 5.0, 100.0);
                OnPropertyChanged();
                NotifyConfigChanged();
            }
        }
    }

    public long MinRamMb
    {
        get => Model.MinRamMb;
        set
        {
            if (Model.MinRamMb != value)
            {
                Model.MinRamMb = Math.Max(0, value);
                OnPropertyChanged();
                NotifyConfigChanged();
            }
        }
    }

    public int CooldownWaitSeconds
    {
        get => Model.CooldownWaitSeconds;
        set
        {
            if (Model.CooldownWaitSeconds != value)
            {
                Model.CooldownWaitSeconds = Math.Max(1, value);
                OnPropertyChanged();
                NotifyConfigChanged();
            }
        }
    }
    #endregion

    #region Gate & Prompt Properties
    public GateType GateType
    {
        get => Model.GateType;
        set
        {
            if (Model.GateType != value)
            {
                Model.GateType = value;
                OnPropertyChanged();
                NotifyConfigChanged();
            }
        }
    }

    public string PromptQuestion
    {
        get => Model.PromptQuestion;
        set
        {
            if (Model.PromptQuestion != value)
            {
                Model.PromptQuestion = value;
                OnPropertyChanged();
                NotifyConfigChanged();
            }
        }
    }

    public int PromptTimeoutSeconds
    {
        get => Model.PromptTimeoutSeconds;
        set
        {
            if (Model.PromptTimeoutSeconds != value)
            {
                Model.PromptTimeoutSeconds = Math.Max(1, value);
                OnPropertyChanged();
                NotifyConfigChanged();
            }
        }
    }

    public bool PromptDefaultAccept
    {
        get => Model.PromptDefaultAccept;
        set
        {
            if (Model.PromptDefaultAccept != value)
            {
                Model.PromptDefaultAccept = value;
                OnPropertyChanged();
                NotifyConfigChanged();
            }
        }
    }
    #endregion

    #region High-Readability Display Properties
    public string PrimaryActionTitle => Type switch
    {
        StartupNodeType.Start => "🚀 Начало автозапуска ОС",
        StartupNodeType.Process => string.IsNullOrWhiteSpace(ExecutablePath)
            ? "⚠ Программа не выбрана"
            : $"▶ Файл: {Path.GetFileName(ExecutablePath.Trim('\"'))}",
        StartupNodeType.Delay => $"⏱ Ждать: {DelayMilliseconds} мс ({DelayMilliseconds / 1000.0:F1} сек)",
        StartupNodeType.Notification => $"🔔 Тост: {(string.IsNullOrWhiteSpace(NotificationTitle) ? "Без заголовка" : NotificationTitle)}",
        StartupNodeType.Condition => $"❓ Проверка: {GetConditionLabel()}",
        StartupNodeType.Loop => $"🔁 Повторов: {LoopMaxIterations}x (шаг {LoopDelayMs} мс)",
        StartupNodeType.LoadGuard => $"🛡 Лимит: CPU ≤ {MaxCpuPercent:F0}%",
        StartupNodeType.Gate => $"⚡ Шлюз: {GateType} (Булева логика)",
        StartupNodeType.UserPrompt => $"💬 Вопрос ({PromptTimeoutSeconds} сек)",
        _ => Title
    };

    public string SecondaryDetailText => Type switch
    {
        StartupNodeType.Start => "Тяните стрелки отсюда ко всем стартовым цепочкам",
        StartupNodeType.Process => BuildProcessDetailText(),
        StartupNodeType.Delay => string.IsNullOrWhiteSpace(Description) ? "Пауза перед запуском следующих узлов" : Description,
        StartupNodeType.Notification => $"Текст: \"{NotificationMessage}\"",
        StartupNodeType.Condition => BuildConditionDetailText(),
        StartupNodeType.Loop => $"Режим: {LoopType} | Выход по успеху: {(LoopBreakOnSuccess ? "Да" : "Нет")}",
        StartupNodeType.LoadGuard => $"Свободная RAM ≥ {MinRamMb} MB | Таймаут: {CooldownWaitSeconds} сек",
        StartupNodeType.Gate => "Объединяет входные сигналы и направляет поток",
        StartupNodeType.UserPrompt => $"\"{PromptQuestion}\" (Авто: {(PromptDefaultAccept ? "Да" : "Нет")})",
        _ => Description
    };

    public string FeaturePillsText => Type switch
    {
        StartupNodeType.Process => $"[Окно: {WindowMode}]{(RunAsAdmin ? " [🛡 Админ]" : "")}{(WaitForExit ? " [⏳ Ждать]" : " [Фон]")}",
        StartupNodeType.Notification => $"[Важность: {NotificationSeverity}]{(NotificationSilent ? " [🔇 Тихий]" : " [🔊 Со звуком]")}",
        StartupNodeType.Condition => InvertCondition ? "[Инверсия: NOT]" : "[Прямая проверка]",
        _ => string.Empty
    };

    public bool HasFeaturePills => !string.IsNullOrWhiteSpace(FeaturePillsText);

    private string BuildProcessDetailText()
    {
        if (string.IsNullOrWhiteSpace(ExecutablePath))
        {
            return "Откройте инспектор справа и укажите путь к .exe / .bat / .ps1";
        }
        if (!string.IsNullOrWhiteSpace(Arguments))
        {
            return $"Аргументы: {Arguments}";
        }
        return $"Путь: {ExecutablePath}";
    }

    private string GetConditionLabel() => ConditionType switch
    {
        ConditionType.InternetAvailable => "Интернет доступен",
        ConditionType.ProcessRunning => "Процесс запущен",
        ConditionType.PathExists => "Файл/папка существует",
        ConditionType.CpuBelow => "Загрузка CPU ниже %",
        ConditionType.RamAvailableAbove => "Свободная RAM выше MB",
        ConditionType.EnvironmentVariable => "Переменная среды",
        ConditionType.DayOfWeek => "День недели",
        ConditionType.ExitCodeSuccess => "Успех пред. узлов",
        _ => ConditionType.ToString()
    };

    private string BuildConditionDetailText()
    {
        if (ConditionType == ConditionType.InternetAvailable)
            return "Пинг 8.8.8.8 / HTTP 204 проверка сети";
        string target = string.IsNullOrWhiteSpace(ConditionTarget) ? "" : $"Цель: {ConditionTarget} ";
        string val = string.IsNullOrWhiteSpace(ConditionValue) ? "" : $"Значение: {ConditionValue}";
        string combined = $"{target}{val}".Trim();
        return string.IsNullOrWhiteSpace(combined) ? "Укажите параметры проверки в инспекторе" : combined;
    }

    public string SummaryText => $"{PrimaryActionTitle} — {SecondaryDetailText}";
    #endregion

    #region Runtime State
    public NodeExecutionState ExecutionState
    {
        get => Model.ExecutionState;
        set
        {
            Model.ExecutionState = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StateText));
            OnPropertyChanged(nameof(ExecutionDurationMs));
            OnPropertyChanged(nameof(DurationBadgeText));
            OnPropertyChanged(nameof(CurrentIteration));
        }
    }

    public string StateText => ExecutionState switch
    {
        NodeExecutionState.Idle => "Готов",
        NodeExecutionState.WaitingDependencies => "Ждет входов",
        NodeExecutionState.Running => CurrentIteration > 0 ? $"Цикл #{CurrentIteration}..." : "Выполняется...",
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
            Model.LastError = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasError));
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(LastError) && ExecutionState == NodeExecutionState.Failed;

    public long ExecutionDurationMs
    {
        get => Model.ExecutionDurationMs;
        set
        {
            Model.ExecutionDurationMs = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(DurationBadgeText));
        }
    }

    public string DurationBadgeText => ExecutionDurationMs > 0 ? $"{ExecutionDurationMs} ms" : string.Empty;

    public int CurrentIteration
    {
        get => Model.CurrentIteration;
        set
        {
            Model.CurrentIteration = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StateText));
        }
    }

    public void RefreshRuntimeState(NodeExecutionState state, string? error)
    {
        Model.ExecutionState = state;
        Model.LastError = error;
        OnPropertyChanged(nameof(ExecutionState));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(LastError));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(ExecutionDurationMs));
        OnPropertyChanged(nameof(DurationBadgeText));
        OnPropertyChanged(nameof(CurrentIteration));
    }
    #endregion

    public ObservableCollection<ConnectorViewModel> InputConnectors { get; } = [];
    public ObservableCollection<ConnectorViewModel> OutputConnectors { get; } = [];

    public ICommand AddInputCommand { get; }
    public ICommand RemoveInputCommand { get; }
    public ICommand SetDelayPresetCommand { get; }

    public NodeViewModel(StartupNode model)
    {
        Model = model;
        _location = new Point(model.X, model.Y);

        AddInputCommand = new RelayCommand(AddInputPort, () => CanModifyInputs);
        RemoveInputCommand = new RelayCommand(RemoveInputPort, () => CanModifyInputs && InputConnectors.Count > 1);
        SetDelayPresetCommand = new RelayCommand(p =>
        {
            if (p != null && int.TryParse(p.ToString(), out int ms))
            {
                DelayMilliseconds = ms;
            }
        });

        RebuildPorts();
    }

    public void AddInputPort()
    {
        if (!CanModifyInputs) return;
        int index = InputConnectors.Count + 1;
        string portName = $"Input_{index}";
        InputConnectors.Add(new ConnectorViewModel(this, portName, $"Вход {index}", isInput: true));
        Model.InputPortCount = InputConnectors.Count;
        (RemoveInputCommand as RelayCommand)?.RaiseCanExecuteChanged();
        NotifyConfigChanged();
    }

    public void RemoveInputPort()
    {
        if (InputConnectors.Count > 1)
        {
            InputConnectors.RemoveAt(InputConnectors.Count - 1);
            Model.InputPortCount = InputConnectors.Count;
            (RemoveInputCommand as RelayCommand)?.RaiseCanExecuteChanged();
            NotifyConfigChanged();
        }
    }

    public void EnsureInputPortExists(string portName)
    {
        if (Type == StartupNodeType.Start ||
            string.IsNullOrWhiteSpace(portName) ||
            InputConnectors.Any(c => string.Equals(c.PortName, portName, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        if (portName.StartsWith("Input_", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(portName["Input_".Length..], out int targetIdx))
        {
            while (InputConnectors.Count < targetIdx)
            {
                AddInputPort();
            }
        }
        else
        {
            InputConnectors.Add(new ConnectorViewModel(this, portName, portName, isInput: true));
            Model.InputPortCount = InputConnectors.Count;
        }
    }

    public void RebuildPorts()
    {
        InputConnectors.Clear();
        OutputConnectors.Clear();

        if (Model.Type == StartupNodeType.Start)
        {
            OutputConnectors.Add(new ConnectorViewModel(this, "Output", "🚀 Старт потока", isInput: false));
            return;
        }

        InputConnectors.Add(new ConnectorViewModel(this, "Input", "Вход 1", isInput: true));
        int count = Math.Max(1, Model.InputPortCount);
        for (int i = 2; i <= count; i++)
        {
            InputConnectors.Add(new ConnectorViewModel(this, $"Input_{i}", $"Вход {i}", isInput: true));
        }

        switch (Model.Type)
        {
            case StartupNodeType.Condition:
                OutputConnectors.Add(new ConnectorViewModel(this, "True", "Да (True)", isInput: false));
                OutputConnectors.Add(new ConnectorViewModel(this, "False", "Нет (False)", isInput: false));
                break;

            case StartupNodeType.Loop:
                OutputConnectors.Add(new ConnectorViewModel(this, "LoopBody", "Тело цикла", isInput: false));
                OutputConnectors.Add(new ConnectorViewModel(this, "Completed", "Завершен", isInput: false));
                break;

            default:
                OutputConnectors.Add(new ConnectorViewModel(this, "Output", "Выход (OK)", isInput: false));
                OutputConnectors.Add(new ConnectorViewModel(this, "Failure", "Сбой (Err)", isInput: false));
                break;
        }

        (RemoveInputCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }

    public ConnectorViewModel? FindInputConnector(string portName)
    {
        EnsureInputPortExists(portName);
        return InputConnectors.FirstOrDefault(c => string.Equals(c.PortName, portName, StringComparison.OrdinalIgnoreCase))
            ?? InputConnectors.FirstOrDefault();
    }

    public ConnectorViewModel? FindOutputConnector(string portName)
    {
        return OutputConnectors.FirstOrDefault(c => string.Equals(c.PortName, portName, StringComparison.OrdinalIgnoreCase))
            ?? OutputConnectors.FirstOrDefault();
    }

    private void NotifyConfigChanged()
    {
        OnPropertyChanged(nameof(PrimaryActionTitle));
        OnPropertyChanged(nameof(SecondaryDetailText));
        OnPropertyChanged(nameof(FeaturePillsText));
        OnPropertyChanged(nameof(HasFeaturePills));
        OnPropertyChanged(nameof(SummaryText));
        ConfigurationChanged?.Invoke(this, EventArgs.Empty);
    }
}