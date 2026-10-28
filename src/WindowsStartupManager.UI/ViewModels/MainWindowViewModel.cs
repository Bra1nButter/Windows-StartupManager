using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using WindowsStartupManager.Core.Engine;
using WindowsStartupManager.Core.Models;
using WindowsStartupManager.Core.Services;

namespace WindowsStartupManager.UI.ViewModels;

public record GroupOption(string Id, string Title);

public class MainWindowViewModel : ViewModelBase
{
    private readonly IProfileRepository _profileRepository;
    private readonly IStartupExecutionEngine _executionEngine;
    private readonly IStartupRegistryService _registryService;
    private readonly ISystemLoadMonitor _loadMonitor;
    private readonly INotificationService _notificationService;
    private readonly DispatcherTimer _loadMonitorTimer;

    private StartupProfile _currentProfile = new();
    private NodeViewModel? _selectedNode;
    private GroupViewModel? _selectedGroup;
    private NodeViewModel? _nodeToAddToSelectedGroup;
    private string _activeView = "NodeGraph";
    private double _cpuUsage;
    private long _availableRamMb;
    private long _totalRamMb = 8192;
    private bool _isWindowsStartupEnabled;
    private double _overallProgress;
    private bool _isRunning;
    private bool _isPaused;
    private string _statusMessage = "Готов к работе";
    private string _searchFilter = string.Empty;
    private string _logSearchFilter = string.Empty;
    private string _startupSearchFilter = string.Empty;
    private bool _isLeftPanelVisible = true;
    private bool _isRightPanelVisible = true;
    private bool _isMinimapVisible = true;
    private double _viewportZoom = 1.0;
    private Point _viewportLocation = new(0, 0);
    private Point _lastContextMenuGraphLocation = new(180, 140);
    private bool _suppressSelectionSync;
    private bool _isMovingGroupChildren;

    public ObservableCollection<StartupProfile> Profiles { get; } = [];

    public StartupProfile CurrentProfile
    {
        get => _currentProfile;
        set
        {
            if (SetProperty(ref _currentProfile, value) && value != null)
            {
                LoadGraphFromProfile(value);
                NotifyLoadSettingsChanged();
            }
        }
    }

    public ObservableCollection<NodeViewModel> Nodes { get; } = [];
    public ObservableCollection<GroupViewModel> Groups { get; } = [];
    public ObservableCollection<object> CanvasElements { get; } = [];
    public ObservableCollection<ConnectionViewModel> Connections { get; } = [];
    public ObservableCollection<ExecutionLogEntry> Logs { get; } = [];
    public ObservableCollection<WindowsStartupEntry> SystemStartupEntries { get; } = [];
    public ObservableCollection<GroupOption> AvailableGroupOptions { get; } = [];
    public ObservableCollection<NodeViewModel> UngroupedNodes { get; } = [];

    public PendingConnectionViewModel PendingConnection { get; } = new();

    public Point LastContextMenuGraphLocation
    {
        get => _lastContextMenuGraphLocation;
        set => SetProperty(ref _lastContextMenuGraphLocation, value);
    }

    public NodeViewModel? NodeToAddToSelectedGroup
    {
        get => _nodeToAddToSelectedGroup;
        set => SetProperty(ref _nodeToAddToSelectedGroup, value);
    }

    public NodeViewModel? SelectedNode
    {
        get => _selectedNode;
        set
        {
            if (SetProperty(ref _selectedNode, value))
            {
                if (!_suppressSelectionSync)
                {
                    _suppressSelectionSync = true;
                    try
                    {
                        foreach (var n in Nodes)
                        {
                            n.IsSelected = n == value;
                        }
                        if (value != null)
                        {
                            foreach (var g in Groups) g.IsSelected = false;
                            SelectedGroup = null;
                        }
                    }
                    finally
                    {
                        _suppressSelectionSync = false;
                    }
                }
                OnPropertyChanged(nameof(HasNothingSelected));
                (RunSelectedNodeCommand as RelayCommand)?.RaiseCanExecuteChanged();
                (DuplicateSelectedNodeCommand as RelayCommand)?.RaiseCanExecuteChanged();
            }
        }
    }

    public GroupViewModel? SelectedGroup
    {
        get => _selectedGroup;
        set
        {
            if (SetProperty(ref _selectedGroup, value))
            {
                if (!_suppressSelectionSync && value != null)
                {
                    _suppressSelectionSync = true;
                    try
                    {
                        foreach (var g in Groups)
                        {
                            g.IsSelected = g == value;
                        }
                        foreach (var n in Nodes) n.IsSelected = false;
                        SelectedNode = null;
                    }
                    finally
                    {
                        _suppressSelectionSync = false;
                    }
                }
                OnPropertyChanged(nameof(HasNothingSelected));
                RefreshGroupMemberships();
            }
        }
    }

    public bool HasNothingSelected => SelectedNode == null && SelectedGroup == null;

    public string ActiveView
    {
        get => _activeView;
        set
        {
            if (SetProperty(ref _activeView, value))
            {
                OnPropertyChanged(nameof(IsNodeGraphView));
                OnPropertyChanged(nameof(IsLinearListView));
                OnPropertyChanged(nameof(IsSystemStartupView));
                OnPropertyChanged(nameof(IsLoadSettingsView));
                OnPropertyChanged(nameof(IsLogsView));

                if (value == "SystemStartup")
                {
                    RefreshSystemStartupEntries();
                }
            }
        }
    }

    public bool IsNodeGraphView => ActiveView == "NodeGraph";
    public bool IsLinearListView => ActiveView == "LinearList";
    public bool IsSystemStartupView => ActiveView == "SystemStartup";
    public bool IsLoadSettingsView => ActiveView == "LoadSettings";
    public bool IsLogsView => ActiveView == "Logs";

    public bool IsLeftPanelVisible
    {
        get => _isLeftPanelVisible;
        set => SetProperty(ref _isLeftPanelVisible, value);
    }

    public bool IsRightPanelVisible
    {
        get => _isRightPanelVisible;
        set => SetProperty(ref _isRightPanelVisible, value);
    }

    public bool IsMinimapVisible
    {
        get => _isMinimapVisible;
        set => SetProperty(ref _isMinimapVisible, value);
    }

    public double ViewportZoom
    {
        get => _viewportZoom;
        set
        {
            double clamped = Math.Clamp(value, 0.25, 2.5);
            if (SetProperty(ref _viewportZoom, clamped))
            {
                OnPropertyChanged(nameof(ZoomPercentText));
            }
        }
    }

    public string ZoomPercentText => $"{ViewportZoom * 100:F0}%";

    public Point ViewportLocation
    {
        get => _viewportLocation;
        set => SetProperty(ref _viewportLocation, value);
    }

    public double CpuUsage
    {
        get => _cpuUsage;
        set => SetProperty(ref _cpuUsage, value);
    }

    public long AvailableRamMb
    {
        get => _availableRamMb;
        set
        {
            if (SetProperty(ref _availableRamMb, value))
            {
                OnPropertyChanged(nameof(RamUsedPercent));
            }
        }
    }

    public long TotalRamMb
    {
        get => _totalRamMb;
        set
        {
            if (SetProperty(ref _totalRamMb, Math.Max(1, value)))
            {
                OnPropertyChanged(nameof(RamUsedPercent));
            }
        }
    }

    public double RamUsedPercent
    {
        get => TotalRamMb > 0
            ? Math.Clamp((double)(TotalRamMb - AvailableRamMb) / TotalRamMb * 100.0, 0.0, 100.0)
            : 0.0;
        set { }
    }

    public bool IsWindowsStartupEnabled
    {
        get => _isWindowsStartupEnabled;
        set
        {
            if (SetProperty(ref _isWindowsStartupEnabled, value))
            {
                _registryService.SetAppStartupEnabled(value, CurrentProfile.Name, runMinimized: true);
            }
        }
    }

    public double OverallProgress
    {
        get => _overallProgress;
        set => SetProperty(ref _overallProgress, value);
    }

    public bool IsRunning
    {
        get => _isRunning;
        set
        {
            if (SetProperty(ref _isRunning, value))
            {
                (RunGraphCommand as RelayCommand)?.RaiseCanExecuteChanged();
                (RunSelectedNodeCommand as RelayCommand)?.RaiseCanExecuteChanged();
                (PauseResumeCommand as RelayCommand)?.RaiseCanExecuteChanged();
                (StopGraphCommand as RelayCommand)?.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsPaused
    {
        get => _isPaused;
        set
        {
            if (SetProperty(ref _isPaused, value))
            {
                OnPropertyChanged(nameof(PauseResumeText));
            }
        }
    }

    public string PauseResumeText => IsPaused ? "▶ Продолжить" : "⏸ Пауза";

    public string StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }

    public string SearchFilter
    {
        get => _searchFilter;
        set
        {
            if (SetProperty(ref _searchFilter, value))
            {
                OnPropertyChanged(nameof(FilteredNodes));
            }
        }
    }

    public string LogSearchFilter
    {
        get => _logSearchFilter;
        set
        {
            if (SetProperty(ref _logSearchFilter, value))
            {
                OnPropertyChanged(nameof(FilteredLogs));
            }
        }
    }

    public string StartupSearchFilter
    {
        get => _startupSearchFilter;
        set
        {
            if (SetProperty(ref _startupSearchFilter, value))
            {
                OnPropertyChanged(nameof(FilteredSystemStartupEntries));
            }
        }
    }

    public IEnumerable<NodeViewModel> FilteredNodes =>
        string.IsNullOrWhiteSpace(SearchFilter)
            ? Nodes
            : Nodes.Where(n => n.Title.Contains(SearchFilter, StringComparison.OrdinalIgnoreCase) ||
                               n.Type.ToString().Contains(SearchFilter, StringComparison.OrdinalIgnoreCase) ||
                               n.SummaryText.Contains(SearchFilter, StringComparison.OrdinalIgnoreCase) ||
                               n.Description.Contains(SearchFilter, StringComparison.OrdinalIgnoreCase));

    public IEnumerable<ExecutionLogEntry> FilteredLogs =>
        string.IsNullOrWhiteSpace(LogSearchFilter)
            ? Logs
            : Logs.Where(l => l.Message.Contains(LogSearchFilter, StringComparison.OrdinalIgnoreCase) ||
                              (l.NodeTitle != null && l.NodeTitle.Contains(LogSearchFilter, StringComparison.OrdinalIgnoreCase)) ||
                              l.Level.ToString().Contains(LogSearchFilter, StringComparison.OrdinalIgnoreCase));

    public IEnumerable<WindowsStartupEntry> FilteredSystemStartupEntries =>
        string.IsNullOrWhiteSpace(StartupSearchFilter)
            ? SystemStartupEntries
            : SystemStartupEntries.Where(e => e.Name.Contains(StartupSearchFilter, StringComparison.OrdinalIgnoreCase) ||
                                              e.Command.Contains(StartupSearchFilter, StringComparison.OrdinalIgnoreCase) ||
                                              e.Location.Contains(StartupSearchFilter, StringComparison.OrdinalIgnoreCase));

    #region Profile & LoadSettings Observable Wrappers
    public string ProfileName
    {
        get => CurrentProfile.Name;
        set
        {
            if (CurrentProfile.Name != value)
            {
                CurrentProfile.Name = value;
                OnPropertyChanged();
                SyncCanvasElements(); RefreshScriptSummary();
            }
        }
    }

    public string ProfileDescription
    {
        get => CurrentProfile.Description;
        set
        {
            if (CurrentProfile.Description != value)
            {
                CurrentProfile.Description = value;
                OnPropertyChanged();
                SyncCanvasElements(); RefreshScriptSummary();
            }
        }
    }

    public bool EnableLoadThrottling
    {
        get => CurrentProfile.LoadSettings.EnableLoadThrottling;
        set
        {
            if (CurrentProfile.LoadSettings.EnableLoadThrottling != value)
            {
                CurrentProfile.LoadSettings.EnableLoadThrottling = value;
                NotifyLoadSettingsChanged();
            }
        }
    }

    public double MaxCpuThresholdPercent
    {
        get => CurrentProfile.LoadSettings.MaxCpuThresholdPercent;
        set
        {
            double clamped = Math.Clamp(value, 10.0, 100.0);
            if (Math.Abs(CurrentProfile.LoadSettings.MaxCpuThresholdPercent - clamped) > 0.01)
            {
                CurrentProfile.LoadSettings.MaxCpuThresholdPercent = clamped;
                NotifyLoadSettingsChanged();
            }
        }
    }

    public long MinAvailableRamMb
    {
        get => CurrentProfile.LoadSettings.MinAvailableRamMb;
        set
        {
            long clamped = Math.Max(64, value);
            if (CurrentProfile.LoadSettings.MinAvailableRamMb != clamped)
            {
                CurrentProfile.LoadSettings.MinAvailableRamMb = clamped;
                NotifyLoadSettingsChanged();
            }
        }
    }

    public int MaxConcurrentProcesses
    {
        get => CurrentProfile.LoadSettings.MaxConcurrentProcesses;
        set
        {
            int clamped = Math.Clamp(value, 1, 32);
            if (CurrentProfile.LoadSettings.MaxConcurrentProcesses != clamped)
            {
                CurrentProfile.LoadSettings.MaxConcurrentProcesses = clamped;
                NotifyLoadSettingsChanged();
            }
        }
    }

    public int StaggerDelayMilliseconds
    {
        get => CurrentProfile.LoadSettings.StaggerDelayMilliseconds;
        set
        {
            int clamped = Math.Max(0, value);
            if (CurrentProfile.LoadSettings.StaggerDelayMilliseconds != clamped)
            {
                CurrentProfile.LoadSettings.StaggerDelayMilliseconds = clamped;
                NotifyLoadSettingsChanged();
            }
        }
    }

    public int MaxCooldownWaitSeconds
    {
        get => CurrentProfile.LoadSettings.MaxCooldownWaitSeconds;
        set
        {
            int clamped = Math.Max(1, value);
            if (CurrentProfile.LoadSettings.MaxCooldownWaitSeconds != clamped)
            {
                CurrentProfile.LoadSettings.MaxCooldownWaitSeconds = clamped;
                NotifyLoadSettingsChanged();
            }
        }
    }

    public int LoadCheckIntervalMs
    {
        get => CurrentProfile.LoadSettings.LoadCheckIntervalMs;
        set
        {
            int clamped = Math.Max(50, value);
            if (CurrentProfile.LoadSettings.LoadCheckIntervalMs != clamped)
            {
                CurrentProfile.LoadSettings.LoadCheckIntervalMs = clamped;
                NotifyLoadSettingsChanged();
            }
        }
    }

    private void NotifyLoadSettingsChanged()
    {
        OnPropertyChanged(nameof(ProfileName));
        OnPropertyChanged(nameof(ProfileDescription));
        OnPropertyChanged(nameof(EnableLoadThrottling));
        OnPropertyChanged(nameof(MaxCpuThresholdPercent));
        OnPropertyChanged(nameof(MinAvailableRamMb));
        OnPropertyChanged(nameof(MaxConcurrentProcesses));
        OnPropertyChanged(nameof(StaggerDelayMilliseconds));
        OnPropertyChanged(nameof(MaxCooldownWaitSeconds));
        OnPropertyChanged(nameof(LoadCheckIntervalMs));
        SyncCanvasElements(); RefreshScriptSummary();
    }
    #endregion

    private string _scriptSummaryText = string.Empty;
    public string ScriptSummaryText
    {
        get => _scriptSummaryText;
        private set => SetProperty(ref _scriptSummaryText, value);
    }

    public void RefreshScriptSummary()
    {
        var sb = new StringBuilder();
        sb.AppendLine("================================================================================");
        sb.AppendLine($" ТЕКСТОВЫЙ СЦЕНАРИЙ ЗАПУСКА: \"{CurrentProfile.Name}\"");
        sb.AppendLine($" Описание: {CurrentProfile.Description}");
        sb.AppendLine($" Создан: {CurrentProfile.CreatedAt:yyyy-MM-dd HH:mm:ss} UTC");
        sb.AppendLine($" Ограничение нагрузки: {(CurrentProfile.LoadSettings.EnableLoadThrottling ? $"Включено (CPU <= {CurrentProfile.LoadSettings.MaxCpuThresholdPercent}%, RAM >= {CurrentProfile.LoadSettings.MinAvailableRamMb} MB, Потоков <= {CurrentProfile.LoadSettings.MaxConcurrentProcesses}, Интервал: {CurrentProfile.LoadSettings.StaggerDelayMilliseconds} мс)" : "Отключено")}");
        sb.AppendLine("================================================================================");
        sb.AppendLine();

        if (Groups.Count > 0)
        {
            sb.AppendLine("📁 ПАПКИ / ГРУППЫ УЗЛОВ:");
            foreach (var g in Groups)
            {
                sb.AppendLine($"  • Папка: [{g.Title}] (Узлов: {g.MemberNodes.Count}, Режим: {g.ExecutionMode}, Включена: {g.IsEnabled}, Задержка: {g.GroupDelayMs} ms)");
            }
            sb.AppendLine();
        }

        sb.AppendLine("📋 ПОРЯДОК И ПРАВИЛА ВЫПОЛНЕНИЯ УЗЛОВ:");
        var orderedNodes = Nodes.OrderBy(n => n.Model.OrderIndex).ToList();
        for (int i = 0; i < orderedNodes.Count; i++)
        {
            var node = orderedNodes[i];
            string groupName = !string.IsNullOrEmpty(node.GroupId) && Groups.Any(g => g.Id == node.GroupId)
                ? $" (в папке \"{Groups.First(g => g.Id == node.GroupId).Title}\")"
                : string.Empty;

            string typeIcon = node.Type switch
            {
                StartupNodeType.Process => "⚙ ПРОЦЕСС",
                StartupNodeType.Delay => "⏱ ЗАДЕРЖКА",
                StartupNodeType.Notification => "🔔 УВЕДОМЛЕНИЕ",
                StartupNodeType.Condition => "🔀 УСЛОВИЕ",
                StartupNodeType.Loop => "🔁 ЦИКЛ",
                StartupNodeType.LoadGuard => "🛡 КОНТРОЛЬ НАГРУЗКИ",
                StartupNodeType.Gate => "⚡ ЛОГИЧЕСКИЙ ШЛЮЗ",
                StartupNodeType.UserPrompt => "💬 ЗАПРОС",
                _ => "📦 УЗЕЛ"
            };

            sb.AppendLine($"[{node.Model.OrderIndex}] {typeIcon}: \"{node.Title}\"{groupName}");
            sb.AppendLine($"    • Статус: {(node.IsEnabled ? "Активен" : "Отключен")} | Входной режим: {node.MultiInputBadge} (Входов: {node.InputConnectors.Count})");

            switch (node.Type)
            {
                case StartupNodeType.Process:
                    sb.AppendLine($"    • Команда: {node.Model.ExecutablePath} {node.Model.Arguments}");
                    sb.AppendLine($"    • Режим окна: {node.Model.WindowMode}, Admin: {node.Model.RunAsAdmin}, Ждать: {node.Model.WaitForExit}, Таймаут: {node.Model.TimeoutSeconds}с");
                    break;
                case StartupNodeType.Delay:
                    sb.AppendLine($"    • Пауза: {node.Model.DelayMilliseconds} мс");
                    break;
                case StartupNodeType.Notification:
                    sb.AppendLine($"    • Центр событий: [{node.Model.NotificationTitle}] \"{node.Model.NotificationMessage}\" (Тип: {node.Model.NotificationSeverity}, Тихий: {node.Model.NotificationSilent})");
                    break;
                case StartupNodeType.Condition:
                    sb.AppendLine($"    • Проверка: {node.Model.ConditionType} [Цель: {node.Model.ConditionTarget}, Значение: {node.Model.ConditionValue}] (Инвертировать NOT: {node.Model.InvertCondition})");
                    break;
                case StartupNodeType.Loop:
                    sb.AppendLine($"    • Цикл: {node.Model.LoopType}, Макс. итераций: {node.Model.LoopMaxIterations}, Шаг: {node.Model.LoopDelayMs} мс, BreakOnSuccess: {node.Model.LoopBreakOnSuccess}");
                    break;
                case StartupNodeType.LoadGuard:
                    sb.AppendLine($"    • Порог: CPU <= {node.Model.MaxCpuPercent}%, RAM >= {node.Model.MinRamMb} MB, Таймаут: {node.Model.CooldownWaitSeconds} сек");
                    break;
                case StartupNodeType.Gate:
                    sb.AppendLine($"    • Логика шлюза: {node.Model.GateType} (AND/OR/XOR/NOT)");
                    break;
                case StartupNodeType.UserPrompt:
                    sb.AppendLine($"    • Вопрос: \"{node.Model.PromptQuestion}\" (Таймаут: {node.Model.PromptTimeoutSeconds} сек, Авто-принятие: {node.Model.PromptDefaultAccept})");
                    break;
            }

            var incoming = Connections.Where(c => c.Target.Node == node).ToList();
            if (incoming.Count > 0)
            {
                var fromStrs = incoming.Select(c => $"{c.Source.Node.Title} [{c.Source.Title}]");
                sb.AppendLine($"    ◀ Входящие связи: {string.Join(", ", fromStrs)}");
            }

            var outgoing = Connections.Where(c => c.Source.Node == node).ToList();
            if (outgoing.Count > 0)
            {
                var toStrs = outgoing.Select(c => $"[{c.Source.Title}] -> {c.Target.Node.Title}");
                sb.AppendLine($"    ▶ Исходящие связи: {string.Join(", ", toStrs)}");
            }

            sb.AppendLine();
        }

        ScriptSummaryText = sb.ToString();
    }

    #region Commands
    public ICommand RunGraphCommand { get; }
    public ICommand RunSelectedNodeCommand { get; }
    public ICommand PauseResumeCommand { get; }
    public ICommand StopGraphCommand { get; }
    public ICommand SaveProfileCommand { get; }
    public ICommand NewProfileCommand { get; }
    public ICommand DeleteProfileCommand { get; }
    public ICommand AddNodeCommand { get; }
    public ICommand AddNodeAtCursorCommand { get; }
    public ICommand DuplicateSelectedNodeCommand { get; }
    public ICommand AddGroupCommand { get; }
    public ICommand AddGroupAtCursorCommand { get; }
    public ICommand MoveNodeToNewGroupCommand { get; }
    public ICommand RemoveNodeFromGroupCommand { get; }
    public ICommand AssignNodeToSelectedGroupCommand { get; }
    public ICommand DisconnectNodeConnectionsCommand { get; }
    public ICommand DeleteSelectedCommand { get; }
    public ICommand AutoLayoutGraphCommand { get; }
    public ICommand ZoomInCommand { get; }
    public ICommand ZoomOutCommand { get; }
    public ICommand ResetViewportCommand { get; }
    public ICommand ToggleLeftPanelCommand { get; }
    public ICommand ToggleRightPanelCommand { get; }
    public ICommand ToggleMinimapCommand { get; }
    public ICommand ClearLogsCommand { get; }
    public ICommand CopyLogsCommand { get; }
    public ICommand SendTestNotificationCommand { get; }
    public ICommand SwitchViewCommand { get; }
    public ICommand MoveNodeUpCommand { get; }
    public ICommand MoveNodeDownCommand { get; }
    public ICommand RefreshSystemStartupCommand { get; }
    public ICommand ImportStartupEntryCommand { get; }

    public ICommand ConnectionStartedCommand { get; }
    public ICommand ConnectionCompletedCommand { get; }
    public ICommand DisconnectConnectorCommand { get; }
    public ICommand RemoveConnectionCommand { get; }
    #endregion

    public MainWindowViewModel(
        IProfileRepository? profileRepository = null,
        IStartupExecutionEngine? executionEngine = null,
        IStartupRegistryService? registryService = null,
        ISystemLoadMonitor? loadMonitor = null,
        INotificationService? notificationService = null)
    {
        _profileRepository = profileRepository ?? new JsonProfileRepository();
        _executionEngine = executionEngine ?? new StartupExecutionEngine();
        _registryService = registryService ?? new WindowsStartupRegistryService();
        _loadMonitor = loadMonitor ?? new WindowsSystemLoadMonitor();
        _notificationService = notificationService ?? new WindowsActionCenterNotificationService();

        _executionEngine.LogEmitted += OnEngineLogEmitted;
        _executionEngine.NodeStateChanged += OnEngineNodeStateChanged;
        _executionEngine.OverallProgressChanged += (s, p) => Application.Current?.Dispatcher.Invoke(() => OverallProgress = p);

        RunGraphCommand = new RelayCommand(async () => await RunGraphAsync(), () => !IsRunning);
        RunSelectedNodeCommand = new RelayCommand(async param =>
        {
            if (param is NodeViewModel target) SelectedNode = target;
            await RunSelectedNodeAsync();
        }, _ => !IsRunning && (SelectedNode != null));
        PauseResumeCommand = new RelayCommand(TogglePauseResume, () => IsRunning);
        StopGraphCommand = new RelayCommand(() => _executionEngine.Stop(), () => IsRunning);
        SaveProfileCommand = new RelayCommand(async () => await SaveCurrentProfileAsync());
        NewProfileCommand = new RelayCommand(CreateNewProfile);
        DeleteProfileCommand = new RelayCommand(DeleteCurrentProfile, () => Profiles.Count > 1);
        AddNodeCommand = new RelayCommand(param => AddNode(param is StartupNodeType t ? t : StartupNodeType.Process, useCursorLocation: false));
        AddNodeAtCursorCommand = new RelayCommand(param => AddNode(param is StartupNodeType t ? t : StartupNodeType.Process, useCursorLocation: true));
        DuplicateSelectedNodeCommand = new RelayCommand(param =>
        {
            if (param is NodeViewModel target) SelectedNode = target;
            DuplicateSelectedNode();
        }, _ => SelectedNode != null);
        AddGroupCommand = new RelayCommand(() => AddGroup(useCursorLocation: false));
        AddGroupAtCursorCommand = new RelayCommand(() => AddGroup(useCursorLocation: true));
        MoveNodeToNewGroupCommand = new RelayCommand(param => MoveNodeToNewGroup(param as NodeViewModel ?? SelectedNode));
        RemoveNodeFromGroupCommand = new RelayCommand(param => RemoveNodeFromGroup(param as NodeViewModel ?? SelectedNode));
        AssignNodeToSelectedGroupCommand = new RelayCommand(() =>
        {
            if (SelectedGroup != null && NodeToAddToSelectedGroup != null)
            {
                AssignNodeToGroup(NodeToAddToSelectedGroup, SelectedGroup);
                NodeToAddToSelectedGroup = UngroupedNodes.FirstOrDefault();
            }
        });
        DisconnectNodeConnectionsCommand = new RelayCommand(param => DisconnectAllNodeConnections(param as NodeViewModel ?? SelectedNode));
        DeleteSelectedCommand = new RelayCommand(param =>
        {
            if (param is NodeViewModel n) SelectedNode = n;
            else if (param is GroupViewModel g) SelectedGroup = g;
            DeleteSelected();
        });
        AutoLayoutGraphCommand = new RelayCommand(AutoLayoutGraph);
        ZoomInCommand = new RelayCommand(() => ViewportZoom += 0.15);
        ZoomOutCommand = new RelayCommand(() => ViewportZoom -= 0.15);
        ResetViewportCommand = new RelayCommand(() => { ViewportZoom = 1.0; ViewportLocation = new Point(0, 0); });
        ToggleLeftPanelCommand = new RelayCommand(() => IsLeftPanelVisible = !IsLeftPanelVisible);
        ToggleRightPanelCommand = new RelayCommand(() => IsRightPanelVisible = !IsRightPanelVisible);
        ToggleMinimapCommand = new RelayCommand(() => IsMinimapVisible = !IsMinimapVisible);
        ClearLogsCommand = new RelayCommand(() => { Logs.Clear(); OnPropertyChanged(nameof(FilteredLogs)); });
        CopyLogsCommand = new RelayCommand(CopyLogsToClipboard);
        SendTestNotificationCommand = new RelayCommand(async () => await SendTestNotificationAsync());
        SwitchViewCommand = new RelayCommand(param => ActiveView = param?.ToString() ?? "NodeGraph");
        MoveNodeUpCommand = new RelayCommand(param => MoveNode(param as NodeViewModel ?? SelectedNode, -1));
        MoveNodeDownCommand = new RelayCommand(param => MoveNode(param as NodeViewModel ?? SelectedNode, 1));
        RefreshSystemStartupCommand = new RelayCommand(RefreshSystemStartupEntries);
        ImportStartupEntryCommand = new RelayCommand(param => ImportStartupEntry(param as WindowsStartupEntry));

        ConnectionStartedCommand = new RelayCommand(param =>
        {
            if (param is ConnectorViewModel c)
            {
                PendingConnection.Source = c;
                PendingConnection.IsVisible = true;
            }
        });

        ConnectionCompletedCommand = new RelayCommand(param =>
        {
            if (param is Nodify.Events.PendingConnectionEventArgs args)
            {
                var src = args.SourceConnector as ConnectorViewModel;
                var tgt = args.TargetConnector as ConnectorViewModel;
                if (src != null && tgt != null)
                {
                    TryConnect(src, tgt);
                }
            }
            else if (param is ConnectorViewModel tgt && PendingConnection.Source != null)
            {
                TryConnect(PendingConnection.Source, tgt);
            }
            PendingConnection.IsVisible = false;
            PendingConnection.Source = null;
        });

        DisconnectConnectorCommand = new RelayCommand(param =>
        {
            if (param is ConnectorViewModel c)
            {
                var toRemove = Connections.Where(conn => conn.Source == c || conn.Target == c).ToList();
                foreach (var conn in toRemove) Connections.Remove(conn);
                c.IsConnected = Connections.Any(conn => conn.Source == c || conn.Target == c);
            }
        });

        RemoveConnectionCommand = new RelayCommand(param =>
        {
            if (param is ConnectionViewModel conn)
            {
                Connections.Remove(conn);
                conn.Source.IsConnected = Connections.Any(c => c.Source == conn.Source || c.Target == conn.Source);
                conn.Target.IsConnected = Connections.Any(c => c.Source == conn.Target || c.Target == conn.Target);
            }
        });

        Nodes.CollectionChanged += (s, e) => { OnPropertyChanged(nameof(FilteredNodes)); RefreshGroupMemberships(); SyncCanvasElements(); SyncCanvasElements(); RefreshScriptSummary(); };
        Connections.CollectionChanged += (s, e) => SyncCanvasElements(); RefreshScriptSummary();
        Groups.CollectionChanged += (s, e) => { RebuildGroupOptions(); RefreshGroupMemberships(); SyncCanvasElements(); SyncCanvasElements(); RefreshScriptSummary(); };
        Logs.CollectionChanged += (s, e) => OnPropertyChanged(nameof(FilteredLogs));
        SystemStartupEntries.CollectionChanged += (s, e) => OnPropertyChanged(nameof(FilteredSystemStartupEntries));

        _isWindowsStartupEnabled = _registryService.IsAppStartupEnabled();

        _loadMonitorTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _loadMonitorTimer.Tick += OnLoadMonitorTick;
        _loadMonitorTimer.Start();

        UpdateLoadSnapshot();
        RefreshSystemStartupEntries();
        _ = LoadInitialProfilesAsync();
    }

    private void OnLoadMonitorTick(object? sender, EventArgs e)
    {
        UpdateLoadSnapshot();
    }

    private void UpdateLoadSnapshot()
    {
        try
        {
            var snap = _loadMonitor.GetCurrentSnapshot();
            CpuUsage = snap.CpuUsagePercent;
            AvailableRamMb = snap.AvailableRamMb;
            TotalRamMb = snap.TotalRamMb;
        }
        catch { }
    }

    private void RebuildGroupOptions()
    {
        AvailableGroupOptions.Clear();
        AvailableGroupOptions.Add(new GroupOption(string.Empty, "(Без папки)"));
        foreach (var g in Groups)
        {
            AvailableGroupOptions.Add(new GroupOption(g.Id, g.Title));
        }
    }

    public void SyncCanvasElements()
    {
        CanvasElements.Clear();
        // Папки добавляются первыми (ZIndex = -10, фон под узлами)
        foreach (var g in Groups)
        {
            CanvasElements.Add(g);
        }
        // Узлы добавляются поверх папок (ZIndex = 10)
        foreach (var n in Nodes)
        {
            CanvasElements.Add(n);
        }
    }
    public void RefreshGroupMemberships()
    {
        foreach (var g in Groups)
        {
            g.UpdateMembers(Nodes.Where(n => n.GroupId == g.Id));
        }

        UngroupedNodes.Clear();
        foreach (var n in Nodes.Where(n => string.IsNullOrEmpty(n.GroupId)))
        {
            UngroupedNodes.Add(n);
        }
        NodeToAddToSelectedGroup ??= UngroupedNodes.FirstOrDefault();

        UpdateGroupNodeVisibility();
    }

    private void AttachNodeHandlers(NodeViewModel vm)
    {
        vm.PropertyChanged += OnNodeVmPropertyChanged;
        vm.NodeMoved += OnNodeMovedOnCanvas;
        vm.ConfigurationChanged += (_, _) =>
        {
            RefreshGroupMemberships();
            SyncCanvasElements(); RefreshScriptSummary();
        };
    }

    private void OnNodeMovedOnCanvas(object? sender, EventArgs e)
    {
        if (_isMovingGroupChildren || sender is not NodeViewModel nodeVm) return;

        // Calculate center of the node card
        var center = new Point(nodeVm.Location.X + nodeVm.Size.Width / 2.0, nodeVm.Location.Y + nodeVm.Size.Height / 2.0);
        var containingGroup = Groups.FirstOrDefault(g => !g.IsCollapsed && g.ContainsPoint(center));

        string? newGroupId = containingGroup?.Id;
        string? curGroupId = string.IsNullOrEmpty(nodeVm.GroupId) ? null : nodeVm.GroupId;

        if (curGroupId != newGroupId)
        {
            nodeVm.GroupId = newGroupId;
            StatusMessage = containingGroup != null
                ? $"Узел \"{nodeVm.Title}\" помещен в папку \"{containingGroup.Title}\""
                : $"Узел \"{nodeVm.Title}\" вынесен из папки";
        }
    }

    private void OnNodeVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NodeViewModel.IsSelected) && sender is NodeViewModel nodeVm)
        {
            if (!_suppressSelectionSync && nodeVm.IsSelected)
            {
                SelectedNode = nodeVm;
            }
        }
        else if (e.PropertyName == nameof(NodeViewModel.GroupId) && sender is NodeViewModel movedNode)
        {
            // If user selected a group via Inspector ComboBox and node is outside group bounds, move it inside
            if (!_isMovingGroupChildren && !string.IsNullOrEmpty(movedNode.GroupId))
            {
                var targetGroup = Groups.FirstOrDefault(g => g.Id == movedNode.GroupId);
                if (targetGroup != null)
                {
                    var center = new Point(movedNode.Location.X + movedNode.Size.Width / 2.0, movedNode.Location.Y + movedNode.Size.Height / 2.0);
                    if (!targetGroup.ContainsPoint(center))
                    {
                        AssignNodeToGroup(movedNode, targetGroup);
                    }
                }
            }
            RefreshGroupMemberships();
        }
    }

    private void AttachGroupHandlers(GroupViewModel vm)
    {
        vm.GroupSelected += (_, _) =>
        {
            if (!_suppressSelectionSync)
            {
                SelectedGroup = vm;
            }
        };
        vm.GroupMoved += (_, delta) =>
        {
            _isMovingGroupChildren = true;
            try
            {
                foreach (var n in Nodes.Where(n => n.GroupId == vm.Id))
                {
                    n.SetLocationWithoutAutoGroup(new Point(n.Location.X + delta.X, n.Location.Y + delta.Y));
                }
            }
            finally
            {
                _isMovingGroupChildren = false;
            }
        };
        vm.CollapseStateChanged += (_, _) => UpdateGroupNodeVisibility();
        vm.AddNodeRequested += (_, _) => AddNodeIntoGroup(vm);
        vm.FitBoundsRequested += (_, _) => FitGroupToMembers(vm);
        vm.RunGroupRequested += async (_, _) => await RunGroupNodesAsync(vm);
        vm.ConfigurationChanged += (_, _) =>
        {
            RebuildGroupOptions();
            SyncCanvasElements(); RefreshScriptSummary();
        };
    }

    public void AssignNodeToGroup(NodeViewModel node, GroupViewModel group)
    {
        _isMovingGroupChildren = true;
        try
        {
            if (group.IsCollapsed)
            {
                group.IsCollapsed = false;
            }
            int idx = group.MemberNodes.Count;
            double targetX = group.Location.X + 25 + (idx % 2) * 265;
            double targetY = group.Location.Y + 55 + (idx / 2) * 185;
            node.SetLocationWithoutAutoGroup(new Point(targetX, targetY));
            node.GroupId = group.Id;
            RefreshGroupMemberships();
            FitGroupToMembers(group);
        }
        finally
        {
            _isMovingGroupChildren = false;
        }
    }

    public void RemoveNodeFromGroup(NodeViewModel? node)
    {
        if (node == null || string.IsNullOrEmpty(node.GroupId)) return;
        _isMovingGroupChildren = true;
        try
        {
            var oldGroup = Groups.FirstOrDefault(g => g.Id == node.GroupId);
            node.GroupId = null;
            node.IsVisibleOnCanvas = true;
            if (oldGroup != null)
            {
                node.SetLocationWithoutAutoGroup(new Point(oldGroup.Location.X + oldGroup.Size.Width + 30, oldGroup.Location.Y));
            }
            RefreshGroupMemberships();
            StatusMessage = $"Узел \"{node.Title}\" извлечен из папки.";
        }
        finally
        {
            _isMovingGroupChildren = false;
        }
    }

    public void MoveNodeToNewGroup(NodeViewModel? node)
    {
        if (node == null) return;
        var group = new NodeGroup
        {
            Id = Guid.NewGuid().ToString("N"),
            Title = $"Папка: {node.Title}",
            X = Math.Max(20, node.Location.X - 30),
            Y = Math.Max(20, node.Location.Y - 55),
            Width = 340,
            Height = 250
        };
        var gvm = new GroupViewModel(group);
        AttachGroupHandlers(gvm);
        Groups.Add(gvm);
        node.GroupId = gvm.Id;
        RefreshGroupMemberships();
        FitGroupToMembers(gvm);
        SelectedGroup = gvm;
        StatusMessage = $"Узел \"{node.Title}\" помещен в новую папку \"{gvm.Title}\".";
    }

    public void AddNodeIntoGroup(GroupViewModel group)
    {
        if (group.IsCollapsed)
        {
            group.IsCollapsed = false;
        }

        int count = group.MemberNodes.Count;
        double x = group.Location.X + 25 + (count % 2) * 265;
        double y = group.Location.Y + 55 + (count / 2) * 185;

        var node = new StartupNode
        {
            Id = Guid.NewGuid().ToString("N"),
            Title = $"Узел {Nodes.Count + 1}",
            Type = StartupNodeType.Process,
            GroupId = group.Id,
            X = x,
            Y = y,
            OrderIndex = Nodes.Count + 1
        };

        var vm = new NodeViewModel(node);
        AttachNodeHandlers(vm);
        Nodes.Add(vm);
        RefreshGroupMemberships();
        FitGroupToMembers(group);
        SelectedNode = vm;
        StatusMessage = $"Добавлен узел \"{vm.Title}\" в папку \"{group.Title}\".";
    }

    public void FitGroupToMembers(GroupViewModel group)
    {
        var members = Nodes.Where(n => n.GroupId == group.Id).ToList();
        if (members.Count == 0) return;

        _isMovingGroupChildren = true;
        try
        {
            double minX = members.Min(m => m.Location.X) - 25;
            double minY = members.Min(m => m.Location.Y) - 52;
            double maxX = members.Max(m => m.Location.X + m.Size.Width) + 25;
            double maxY = members.Max(m => m.Location.Y + m.Size.Height) + 25;

            group.Location = new Point(minX, minY);
            group.Size = new Size(Math.Max(300, maxX - minX), group.IsCollapsed ? 74 : Math.Max(220, maxY - minY));
            StatusMessage = $"Размер папки \"{group.Title}\" подогнан под {members.Count} узл.";
        }
        finally
        {
            _isMovingGroupChildren = false;
        }
    }

    public async Task RunGroupNodesAsync(GroupViewModel group)
    {
        if (IsRunning) return;
        var members = Nodes.Where(n => n.GroupId == group.Id && n.IsEnabled).OrderBy(n => n.OrderIndex).ToList();
        if (members.Count == 0)
        {
            StatusMessage = $"В папке \"{group.Title}\" нет активных узлов для запуска.";
            return;
        }

        SyncToProfile();
        IsRunning = true;
        StatusMessage = $"Запуск папки \"{group.Title}\" ({members.Count} узл.)...";

        try
        {
            if (group.GroupDelayMs > 0)
            {
                await Task.Delay(group.GroupDelayMs);
            }

            if (group.ExecutionMode == GroupExecutionMode.Sequential)
            {
                foreach (var n in members)
                {
                    await _executionEngine.ExecuteNodeIsolatedAsync(n.Model, CurrentProfile);
                }
            }
            else
            {
                await Task.WhenAll(members.Select(n => _executionEngine.ExecuteNodeIsolatedAsync(n.Model, CurrentProfile)));
            }

            StatusMessage = $"Папка \"{group.Title}\" успешно выполнена!";
        }
        finally
        {
            IsRunning = false;
        }
    }

    private void UpdateGroupNodeVisibility()
    {
        var collapsedGroupIds = Groups.Where(g => g.IsCollapsed).Select(g => g.Id).ToHashSet();
        foreach (var node in Nodes)
        {
            node.IsVisibleOnCanvas = string.IsNullOrEmpty(node.GroupId) || !collapsedGroupIds.Contains(node.GroupId!);
        }
    }

    private async Task LoadInitialProfilesAsync()
    {
        var loaded = await _profileRepository.LoadProfilesAsync();
        Profiles.Clear();
        foreach (var p in loaded)
        {
            Profiles.Add(p);
        }

        var def = Profiles.FirstOrDefault(p => p.IsDefault) ?? Profiles.FirstOrDefault();
        if (def != null)
        {
            CurrentProfile = def;
        }
        (DeleteProfileCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }

    public void LoadGraphFromProfile(StartupProfile profile)
    {
        Nodes.Clear();
        Groups.Clear();
        Connections.Clear();

        foreach (var g in profile.Groups)
        {
            var gvm = new GroupViewModel(g);
            AttachGroupHandlers(gvm);
            Groups.Add(gvm);
        }
        RebuildGroupOptions();

        var nodeVmMap = new Dictionary<string, NodeViewModel>();
        foreach (var n in profile.Nodes)
        {
            var vm = new NodeViewModel(n);
            AttachNodeHandlers(vm);
            Nodes.Add(vm);
            nodeVmMap[n.Id] = vm;
        }

        var usedInputPorts = new HashSet<ConnectorViewModel>();
        foreach (var c in profile.Connections)
        {
            if (nodeVmMap.TryGetValue(c.SourceNodeId, out var srcNode) &&
                nodeVmMap.TryGetValue(c.TargetNodeId, out var tgtNode))
            {
                var srcPort = srcNode.FindOutputConnector(c.SourcePort) ?? srcNode.OutputConnectors.FirstOrDefault();
                var tgtPort = tgtNode.FindInputConnector(c.TargetPort) ?? tgtNode.InputConnectors.FirstOrDefault();

                if (tgtPort != null && usedInputPorts.Contains(tgtPort) && string.Equals(c.TargetPort, "Input", StringComparison.OrdinalIgnoreCase))
                {
                    tgtNode.AddInputPort();
                    tgtPort = tgtNode.InputConnectors.Last();
                    c.TargetPort = tgtPort.PortName;
                }

                if (srcPort != null && tgtPort != null)
                {
                    usedInputPorts.Add(tgtPort);
                    Connections.Add(new ConnectionViewModel(c, srcPort, tgtPort));
                }
            }
        }

        RefreshGroupMemberships();
        SelectedNode = Nodes.FirstOrDefault();
        StatusMessage = $"Загружен профиль \"{profile.Name}\" ({Nodes.Count} узлов, {Groups.Count} папок)";
        SyncCanvasElements(); RefreshScriptSummary();
    }

    public void SyncToProfile()
    {
        CurrentProfile.Nodes = Nodes.Select(vm => vm.Model).ToList();
        CurrentProfile.Groups = Groups.Select(vm => vm.Model).ToList();
        CurrentProfile.Connections = Connections.Select(vm => vm.Model).ToList();
    }

    public async Task SaveCurrentProfileAsync()
    {
        SyncToProfile();
        CurrentProfile.ModifiedAt = DateTime.UtcNow;
        await _profileRepository.SaveProfilesAsync(Profiles.ToList());
        StatusMessage = $"Профиль \"{CurrentProfile.Name}\" успешно сохранен!";
        AddLog(LogLevel.Info, $"Профиль \"{CurrentProfile.Name}\" сохранен на диск.");
    }

    public void CreateNewProfile()
    {
        var newProf = new StartupProfile
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = $"Профиль запуска {Profiles.Count + 1}",
            Description = "Пользовательский профиль запуска и правил",
            IsDefault = false
        };

        Profiles.Add(newProf);
        CurrentProfile = newProf;
        (DeleteProfileCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }

    public void DeleteCurrentProfile()
    {
        if (Profiles.Count <= 1) return;
        var toRemove = CurrentProfile;
        Profiles.Remove(toRemove);
        CurrentProfile = Profiles.First();
        (DeleteProfileCommand as RelayCommand)?.RaiseCanExecuteChanged();
        _ = SaveCurrentProfileAsync();
    }

    public void AddNode(StartupNodeType type, bool useCursorLocation = false)
    {
        double x = useCursorLocation
            ? LastContextMenuGraphLocation.X
            : Math.Max(60, ViewportLocation.X + 180 + (Nodes.Count * 35) % 380);
        double y = useCursorLocation
            ? LastContextMenuGraphLocation.Y
            : Math.Max(60, ViewportLocation.Y + 120 + (Nodes.Count * 30) % 280);

        // Check if spawned inside an existing group
        var targetGroup = Groups.FirstOrDefault(g => !g.IsCollapsed && g.ContainsPoint(new Point(x + 100, y + 60))) ?? SelectedGroup;

        var node = new StartupNode
        {
            Id = Guid.NewGuid().ToString("N"),
            Title = type switch
            {
                StartupNodeType.Process => "Запуск программы",
                StartupNodeType.Delay => "Задержка (Пауза)",
                StartupNodeType.Notification => "Уведомление Windows",
                StartupNodeType.Condition => "Логическое условие",
                StartupNodeType.Loop => "Цикл / Повтор",
                StartupNodeType.LoadGuard => "Контроль нагрузки",
                StartupNodeType.Gate => "Логический шлюз",
                StartupNodeType.UserPrompt => "Запрос пользователю",
                _ => "Новый узел"
            },
            Type = type,
            GroupId = targetGroup?.Id,
            X = x,
            Y = y,
            OrderIndex = Nodes.Count + 1
        };

        var vm = new NodeViewModel(node);
        AttachNodeHandlers(vm);
        Nodes.Add(vm);
        RefreshGroupMemberships();
        SelectedNode = vm;
        StatusMessage = $"Добавлен узел: {vm.Title}";
    }

    public void DuplicateSelectedNode()
    {
        if (SelectedNode == null) return;
        var copy = SelectedNode.Model.Clone();
        copy.Title = $"{SelectedNode.Title} (Копия)";
        copy.X = SelectedNode.Location.X + 45;
        copy.Y = SelectedNode.Location.Y + 45;
        copy.OrderIndex = Nodes.Count + 1;

        var vm = new NodeViewModel(copy);
        AttachNodeHandlers(vm);
        Nodes.Add(vm);
        RefreshGroupMemberships();
        SelectedNode = vm;
        StatusMessage = $"Создана копия узла: {vm.Title}";
    }

    public void AddGroup(bool useCursorLocation = false)
    {
        double x = useCursorLocation ? LastContextMenuGraphLocation.X : Math.Max(60, ViewportLocation.X + 140);
        double y = useCursorLocation ? LastContextMenuGraphLocation.Y : Math.Max(60, ViewportLocation.Y + 100);

        var group = new NodeGroup
        {
            Id = Guid.NewGuid().ToString("N"),
            Title = $"Папка {Groups.Count + 1}",
            X = x,
            Y = y,
            Width = 540,
            Height = 310
        };

        var vm = new GroupViewModel(group);
        AttachGroupHandlers(vm);
        Groups.Add(vm);

        // Automatically capture any ungrouped nodes lying inside the newly created folder rectangle
        foreach (var n in Nodes.Where(n => string.IsNullOrEmpty(n.GroupId)))
        {
            var center = new Point(n.Location.X + n.Size.Width / 2.0, n.Location.Y + n.Size.Height / 2.0);
            if (vm.ContainsPoint(center))
            {
                n.GroupId = vm.Id;
            }
        }

        RefreshGroupMemberships();
        SelectedGroup = vm;
        StatusMessage = $"Создана папка: {vm.Title}";
    }

    public void DisconnectAllNodeConnections(NodeViewModel? node)
    {
        if (node == null) return;
        var connsToRemove = Connections.Where(c => c.Source.Node == node || c.Target.Node == node).ToList();
        foreach (var c in connsToRemove)
        {
            Connections.Remove(c);
            c.Source.IsConnected = Connections.Any(rem => rem.Source == c.Source || rem.Target == c.Source);
            c.Target.IsConnected = Connections.Any(rem => rem.Source == c.Target || rem.Target == c.Target);
        }
        StatusMessage = $"Отсоединены все связи узла \"{node.Title}\".";
    }

    public void DeleteSelected()
    {
        if (SelectedNode != null)
        {
            var nodeToDelete = SelectedNode;
            DisconnectAllNodeConnections(nodeToDelete);
            Nodes.Remove(nodeToDelete);
            RefreshGroupMemberships();
            SelectedNode = Nodes.FirstOrDefault();
            StatusMessage = $"Удален узел: {nodeToDelete.Title}";
        }
        else if (SelectedGroup != null)
        {
            var grpToDelete = SelectedGroup;
            foreach (var n in Nodes.Where(n => n.GroupId == grpToDelete.Id))
            {
                n.GroupId = null;
                n.IsVisibleOnCanvas = true;
            }
            Groups.Remove(grpToDelete);
            RefreshGroupMemberships();
            SelectedGroup = null;
            StatusMessage = $"Удалена папка: {grpToDelete.Title}";
        }
    }

    public void AutoLayoutGraph()
    {
        if (Nodes.Count == 0) return;

        _isMovingGroupChildren = true;
        try
        {
            var depth = Nodes.ToDictionary(n => n.Id, _ => 0);
            bool changed = true;
            int guard = 0;
            while (changed && guard < Nodes.Count + 2)
            {
                changed = false;
                guard++;
                foreach (var conn in Connections)
                {
                    int srcDepth = depth.GetValueOrDefault(conn.Source.Node.Id, 0);
                    int tgtDepth = depth.GetValueOrDefault(conn.Target.Node.Id, 0);
                    if (srcDepth + 1 > tgtDepth)
                    {
                        depth[conn.Target.Node.Id] = srcDepth + 1;
                        changed = true;
                    }
                }
            }

            var columns = Nodes.GroupBy(n => depth.GetValueOrDefault(n.Id, 0)).OrderBy(g => g.Key).ToList();
            const double startX = 80;
            const double startY = 90;
            const double colWidth = 315;
            const double rowHeight = 200;

            int orderCounter = 1;
            foreach (var col in columns)
            {
                int rowIdx = 0;
                foreach (var node in col.OrderBy(n => n.GroupId ?? string.Empty).ThenBy(n => n.OrderIndex))
                {
                    node.SetLocationWithoutAutoGroup(new Point(startX + col.Key * colWidth, startY + rowIdx * rowHeight));
                    node.OrderIndex = orderCounter++;
                    rowIdx++;
                }
            }

            foreach (var group in Groups)
            {
                FitGroupToMembers(group);
            }
        }
        finally
        {
            _isMovingGroupChildren = false;
        }

        SyncCanvasElements(); RefreshScriptSummary();
        StatusMessage = "Выполнена автоматическая раскладка графа по уровням зависимостей (DAG).";
    }

    public bool TryConnect(ConnectorViewModel source, ConnectorViewModel target)
    {
        if (source == null || target == null || source == target) return false;
        if (source.IsInput == target.IsInput) return false;
        if (source.Node == target.Node) return false;

        var outPin = !source.IsInput ? source : target;
        var inPin = source.IsInput ? source : target;

        bool exists = Connections.Any(c => c.Source == outPin && c.Target == inPin);
        if (exists) return false;

        var conn = new NodeConnection(outPin.Node.Id, inPin.Node.Id, outPin.PortName, inPin.PortName);
        var vm = new ConnectionViewModel(conn, outPin, inPin);
        Connections.Add(vm);

        StatusMessage = $"Соединено: {outPin.Node.Title} [{outPin.Title}] -> {inPin.Node.Title} [{inPin.Title}]";
        return true;
    }

    public async Task RunGraphAsync()
    {
        if (IsRunning) return;

        SyncToProfile();
        IsRunning = true;
        IsPaused = false;
        OverallProgress = 0;
        StatusMessage = "Выполнение плана запуска...";

        try
        {
            await _executionEngine.ExecuteProfileAsync(CurrentProfile);
            StatusMessage = "План запуска успешно выполнен!";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Выполнение отменено.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Ошибка выполнения: {ex.Message}";
        }
        finally
        {
            IsRunning = false;
            IsPaused = false;
        }
    }

    public async Task RunSelectedNodeAsync()
    {
        if (IsRunning || SelectedNode == null) return;

        SyncToProfile();
        IsRunning = true;
        StatusMessage = $"Тестирование узла \"{SelectedNode.Title}\"...";

        try
        {
            var res = await _executionEngine.ExecuteNodeIsolatedAsync(SelectedNode.Model, CurrentProfile);
            StatusMessage = res.IsSuccess
                ? $"Узел \"{SelectedNode.Title}\" выполнен успешно ({res.DurationMilliseconds} мс)"
                : $"Сбой узла \"{SelectedNode.Title}\": {res.Message}";
        }
        finally
        {
            IsRunning = false;
        }
    }

    public void TogglePauseResume()
    {
        if (!IsRunning) return;
        if (IsPaused)
        {
            _executionEngine.Resume();
            IsPaused = false;
            StatusMessage = "Выполнение возобновлено.";
        }
        else
        {
            _executionEngine.Pause();
            IsPaused = true;
            StatusMessage = "Выполнение приостановлено.";
        }
    }

    public async Task SendTestNotificationAsync()
    {
        StatusMessage = "Отправка тестового уведомления в Центр событий Windows...";
        bool ok = await _notificationService.SendNotificationAsync(
            "Windows Startup Manager",
            "Тестовое уведомление: связь с Центром событий Windows успешно установлена!",
            NotificationSeverity.Success);

        StatusMessage = ok ? "Тестовое уведомление доставлено в Центр событий!" : "Уведомление отправлено в журнал.";
    }

    public void RefreshSystemStartupEntries()
    {
        SystemStartupEntries.Clear();
        foreach (var item in _registryService.GetExistingStartupItems())
        {
            SystemStartupEntries.Add(item);
        }
    }

    public void ImportStartupEntry(WindowsStartupEntry? entry)
    {
        if (entry == null) return;

        var (exe, args) = ParseCommandLine(entry.Command);
        var node = new StartupNode
        {
            Id = Guid.NewGuid().ToString("N"),
            Title = entry.Name,
            Description = $"Импортировано из {entry.Location}",
            Type = StartupNodeType.Process,
            ExecutablePath = exe,
            Arguments = args,
            X = 120 + (Nodes.Count * 35) % 400,
            Y = 120 + (Nodes.Count * 30) % 300,
            OrderIndex = Nodes.Count + 1
        };

        var vm = new NodeViewModel(node);
        AttachNodeHandlers(vm);
        Nodes.Add(vm);
        RefreshGroupMemberships();
        SelectedNode = vm;
        ActiveView = "NodeGraph";
        StatusMessage = $"Импортирован элемент автозагрузки \"{entry.Name}\" в граф правил!";
        AddLog(LogLevel.Info, $"Импортирован узел \"{entry.Name}\" ({exe} {args}) из {entry.Location}.");
    }

    private static (string Exe, string Args) ParseCommandLine(string rawCommand)
    {
        if (string.IsNullOrWhiteSpace(rawCommand)) return (string.Empty, string.Empty);
        string cmd = rawCommand.Trim();
        if (cmd.StartsWith('"'))
        {
            int endQuote = cmd.IndexOf('"', 1);
            if (endQuote > 1)
            {
                string exe = cmd[1..endQuote];
                string args = cmd[(endQuote + 1)..].Trim();
                return (exe, args);
            }
        }

        int exeIdx = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exeIdx > 0)
        {
            int splitPos = exeIdx + 4;
            string exe = cmd[..splitPos].Trim();
            string args = cmd[splitPos..].Trim();
            return (exe, args);
        }

        var parts = cmd.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length switch
        {
            0 => (string.Empty, string.Empty),
            1 => (parts[0], string.Empty),
            _ => (parts[0], parts[1])
        };
    }

    private void CopyLogsToClipboard()
    {
        try
        {
            var text = string.Join(Environment.NewLine, FilteredLogs.Reverse().Select(l => l.ToString()));
            Clipboard.SetText(string.IsNullOrEmpty(text) ? "Журнал пуст" : text);
            StatusMessage = "Журнал событий скопирован в буфер обмена.";
        }
        catch { }
    }

    private void MoveNode(NodeViewModel? node, int direction)
    {
        if (node == null) return;
        int oldIdx = Nodes.IndexOf(node);
        int newIdx = oldIdx + direction;
        if (newIdx >= 0 && newIdx < Nodes.Count)
        {
            Nodes.Move(oldIdx, newIdx);
            for (int i = 0; i < Nodes.Count; i++)
            {
                Nodes[i].OrderIndex = i + 1;
            }
            OnPropertyChanged(nameof(FilteredNodes));
            SyncCanvasElements(); RefreshScriptSummary();
        }
    }

    private void OnEngineLogEmitted(object? sender, ExecutionLogEntry entry)
    {
        Application.Current?.Dispatcher.Invoke(() =>
        {
            Logs.Insert(0, entry);
            if (Logs.Count > 500) Logs.RemoveAt(Logs.Count - 1);
        });
    }

    private void OnEngineNodeStateChanged(object? sender, (string NodeId, NodeExecutionState State, string? Error) args)
    {
        Application.Current?.Dispatcher.Invoke(() =>
        {
            var node = Nodes.FirstOrDefault(n => n.Id == args.NodeId);
            node?.RefreshRuntimeState(args.State, args.Error);
        });
    }

    private void AddLog(LogLevel level, string msg)
    {
        Application.Current?.Dispatcher.Invoke(() =>
        {
            Logs.Insert(0, new ExecutionLogEntry
            {
                Level = level,
                Message = msg,
                Timestamp = DateTime.Now
            });
        });
    }
}