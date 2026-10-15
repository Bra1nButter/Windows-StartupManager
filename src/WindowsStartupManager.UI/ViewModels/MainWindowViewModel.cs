using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using WindowsStartupManager.Core.Engine;
using WindowsStartupManager.Core.Models;
using WindowsStartupManager.Core.Services;

namespace WindowsStartupManager.UI.ViewModels;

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
    private string _activeView = "NodeGraph"; // "NodeGraph" or "LinearList" or "Logs"
    private double _cpuUsage;
    private long _availableRamMb;
    private bool _isWindowsStartupEnabled;
    private double _overallProgress;
    private bool _isRunning;
    private bool _isPaused;
    private string _statusMessage = "Готов к работе";
    private string _searchFilter = string.Empty;

    public ObservableCollection<StartupProfile> Profiles { get; } = [];

    public StartupProfile CurrentProfile
    {
        get => _currentProfile;
        set
        {
            if (SetProperty(ref _currentProfile, value))
            {
                LoadGraphFromProfile(value);
            }
        }
    }

    public ObservableCollection<NodeViewModel> Nodes { get; } = [];
    public ObservableCollection<GroupViewModel> Groups { get; } = [];
    public ObservableCollection<ConnectionViewModel> Connections { get; } = [];
    public ObservableCollection<ExecutionLogEntry> Logs { get; } = [];

    public PendingConnectionViewModel PendingConnection { get; } = new();

    public NodeViewModel? SelectedNode
    {
        get => _selectedNode;
        set
        {
            if (SetProperty(ref _selectedNode, value) && value != null)
            {
                SelectedGroup = null;
            }
        }
    }

    public GroupViewModel? SelectedGroup
    {
        get => _selectedGroup;
        set
        {
            if (SetProperty(ref _selectedGroup, value) && value != null)
            {
                SelectedNode = null;
            }
        }
    }

    public string ActiveView
    {
        get => _activeView;
        set
        {
            if (SetProperty(ref _activeView, value))
            {
                OnPropertyChanged(nameof(IsNodeGraphView));
                OnPropertyChanged(nameof(IsLinearListView));
                OnPropertyChanged(nameof(IsLogsView));
            }
        }
    }

    public bool IsNodeGraphView => ActiveView == "NodeGraph";
    public bool IsLinearListView => ActiveView == "LinearList";
    public bool IsLogsView => ActiveView == "Logs";

    public double CpuUsage
    {
        get => _cpuUsage;
        set => SetProperty(ref _cpuUsage, value);
    }

    public long AvailableRamMb
    {
        get => _availableRamMb;
        set => SetProperty(ref _availableRamMb, value);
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

    public string PauseResumeText => IsPaused ? "Возобновить" : "Пауза";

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

    public IEnumerable<NodeViewModel> FilteredNodes =>
        string.IsNullOrWhiteSpace(SearchFilter)
            ? Nodes
            : Nodes.Where(n => n.Title.Contains(SearchFilter, StringComparison.OrdinalIgnoreCase) ||
                               n.Type.ToString().Contains(SearchFilter, StringComparison.OrdinalIgnoreCase) ||
                               n.Description.Contains(SearchFilter, StringComparison.OrdinalIgnoreCase));

    private string _scriptSummaryText = string.Empty;
    public string ScriptSummaryText
    {
        get => _scriptSummaryText;
        private set => SetProperty(ref _scriptSummaryText, value);
    }

    public void RefreshScriptSummary()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("================================================================================");
        sb.AppendLine($" ТЕКСТОВЫЙ СЦЕНАРИЙ ЗАПУСКА: \"{CurrentProfile.Name}\"");
        sb.AppendLine($" Описание: {CurrentProfile.Description}");
        sb.AppendLine($" Создан: {CurrentProfile.CreatedAt:yyyy-MM-dd HH:mm:ss} UTC");
        sb.AppendLine($" Ограничение нагрузки: {(CurrentProfile.LoadSettings.EnableLoadThrottling ? $"Включено (CPU <= {CurrentProfile.LoadSettings.MaxCpuThresholdPercent}%, Concurrency <= {CurrentProfile.LoadSettings.MaxConcurrentProcesses})" : "Отключено")}");
        sb.AppendLine("================================================================================");
        sb.AppendLine();

        if (Groups.Count > 0)
        {
            sb.AppendLine("📁 ГРУППЫ УЗЛОВ:");
            foreach (var g in Groups)
            {
                sb.AppendLine($"  • Группа: [{g.Title}] (Режим: {g.ExecutionMode}, Включена: {g.IsEnabled}, Задержка: {g.GroupDelayMs} ms)");
            }
            sb.AppendLine();
        }

        sb.AppendLine("📋 ПОРЯДОК И ПРАВИЛА ВЫПОЛНЕНИЯ УЗЛОВ:");
        var orderedNodes = Nodes.OrderBy(n => n.Model.OrderIndex).ToList();
        for (int i = 0; i < orderedNodes.Count; i++)
        {
            var node = orderedNodes[i];
            string groupName = !string.IsNullOrEmpty(node.GroupId) && Groups.Any(g => g.Id == node.GroupId)
                ? $" (в группе \"{Groups.First(g => g.Id == node.GroupId).Title}\")"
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
            sb.AppendLine($"    • Статус: {(node.IsEnabled ? "Активен" : "Отключен")} | Входной режим: {node.MultiInputBadge}");

            switch (node.Type)
            {
                case StartupNodeType.Process:
                    sb.AppendLine($"    • Команда: {node.Model.ExecutablePath} {node.Model.Arguments}");
                    sb.AppendLine($"    • Режим окна: {node.Model.WindowMode}, Admin: {node.Model.RunAsAdmin}, Ждать: {node.Model.WaitForExit}");
                    break;
                case StartupNodeType.Delay:
                    sb.AppendLine($"    • Пауза: {node.Model.DelayMilliseconds} мс");
                    break;
                case StartupNodeType.Notification:
                    sb.AppendLine($"    • Центр событий: [{node.Model.NotificationTitle}] \"{node.Model.NotificationMessage}\" (Тип: {node.Model.NotificationSeverity})");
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
    public ICommand PauseResumeCommand { get; }
    public ICommand StopGraphCommand { get; }
    public ICommand SaveProfileCommand { get; }
    public ICommand NewProfileCommand { get; }
    public ICommand DeleteProfileCommand { get; }
    public ICommand AddNodeCommand { get; }
    public ICommand AddGroupCommand { get; }
    public ICommand DeleteSelectedCommand { get; }
    public ICommand ClearLogsCommand { get; }
    public ICommand SendTestNotificationCommand { get; }
    public ICommand SwitchViewCommand { get; }
    public ICommand MoveNodeUpCommand { get; }
    public ICommand MoveNodeDownCommand { get; }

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

        // Execution engine events
        _executionEngine.LogEmitted += OnEngineLogEmitted;
        _executionEngine.NodeStateChanged += OnEngineNodeStateChanged;
        _executionEngine.OverallProgressChanged += (s, p) => Application.Current?.Dispatcher.Invoke(() => OverallProgress = p);

        // Commands
        RunGraphCommand = new RelayCommand(async () => await RunGraphAsync(), () => !IsRunning);
        PauseResumeCommand = new RelayCommand(TogglePauseResume, () => IsRunning);
        StopGraphCommand = new RelayCommand(() => _executionEngine.Stop(), () => IsRunning);
        SaveProfileCommand = new RelayCommand(async () => await SaveCurrentProfileAsync());
        NewProfileCommand = new RelayCommand(CreateNewProfile);
        DeleteProfileCommand = new RelayCommand(DeleteCurrentProfile, () => Profiles.Count > 1);
        AddNodeCommand = new RelayCommand(param => AddNode(param as StartupNodeType? ?? StartupNodeType.Process));
        AddGroupCommand = new RelayCommand(AddGroup);
        DeleteSelectedCommand = new RelayCommand(DeleteSelected);
        ClearLogsCommand = new RelayCommand(() => Logs.Clear());
        SendTestNotificationCommand = new RelayCommand(async () => await SendTestNotificationAsync());
        SwitchViewCommand = new RelayCommand(param => ActiveView = param?.ToString() ?? "NodeGraph");
        MoveNodeUpCommand = new RelayCommand(param => MoveNode(param as NodeViewModel, -1));
        MoveNodeDownCommand = new RelayCommand(param => MoveNode(param as NodeViewModel, 1));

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

        Nodes.CollectionChanged += (s, e) => { OnPropertyChanged(nameof(FilteredNodes)); RefreshScriptSummary(); };
        Connections.CollectionChanged += (s, e) => RefreshScriptSummary();
        Groups.CollectionChanged += (s, e) => RefreshScriptSummary();

        // Registry status
        _isWindowsStartupEnabled = _registryService.IsAppStartupEnabled();

        // System Load Monitor Timer
        _loadMonitorTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _loadMonitorTimer.Tick += OnLoadMonitorTick;
        _loadMonitorTimer.Start();

        // Initial snapshot
        UpdateLoadSnapshot();

        // Load profiles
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
        }
        catch { }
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
    }

    public void LoadGraphFromProfile(StartupProfile profile)
    {
        Nodes.Clear();
        Groups.Clear();
        Connections.Clear();

        // Load groups
        foreach (var g in profile.Groups)
        {
            Groups.Add(new GroupViewModel(g));
        }

        // Load nodes
        var nodeVmMap = new Dictionary<string, NodeViewModel>();
        foreach (var n in profile.Nodes)
        {
            var vm = new NodeViewModel(n);
            Nodes.Add(vm);
            nodeVmMap[n.Id] = vm;
        }

        // Load connections
        foreach (var c in profile.Connections)
        {
            if (nodeVmMap.TryGetValue(c.SourceNodeId, out var srcNode) &&
                nodeVmMap.TryGetValue(c.TargetNodeId, out var tgtNode))
            {
                var srcPort = srcNode.FindOutputConnector(c.SourcePort) ?? srcNode.OutputConnectors.FirstOrDefault();
                var tgtPort = tgtNode.FindInputConnector(c.TargetPort) ?? tgtNode.InputConnectors.FirstOrDefault();

                if (srcPort != null && tgtPort != null)
                {
                    Connections.Add(new ConnectionViewModel(c, srcPort, tgtPort));
                }
            }
        }

        SelectedNode = Nodes.FirstOrDefault();
        StatusMessage = $"Загружен профиль \"{profile.Name}\" ({Nodes.Count} узлов)";
        RefreshScriptSummary();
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
            Name = $"Новый профиль {Profiles.Count + 1}",
            Description = "Пользовательский профиль запуска",
            IsDefault = false
        };

        Profiles.Add(newProf);
        CurrentProfile = newProf;
    }

    public void DeleteCurrentProfile()
    {
        if (Profiles.Count <= 1) return;
        var toRemove = CurrentProfile;
        Profiles.Remove(toRemove);
        CurrentProfile = Profiles.First();
        _ = SaveCurrentProfileAsync();
    }

    public void AddNode(StartupNodeType type)
    {
        double x = 120 + (Nodes.Count * 30) % 400;
        double y = 120 + (Nodes.Count * 25) % 300;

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
                StartupNodeType.UserPrompt => "Запрос пользователя",
                _ => "Новый узел"
            },
            Type = type,
            X = x,
            Y = y,
            OrderIndex = Nodes.Count + 1
        };

        var vm = new NodeViewModel(node);
        Nodes.Add(vm);
        SelectedNode = vm;
        StatusMessage = $"Добавлен узел: {vm.Title}";
    }

    public void AddGroup()
    {
        var group = new NodeGroup
        {
            Id = Guid.NewGuid().ToString("N"),
            Title = $"Группа {Groups.Count + 1}",
            X = 100,
            Y = 100,
            Width = 450,
            Height = 280
        };

        var vm = new GroupViewModel(group);
        Groups.Add(vm);
        SelectedGroup = vm;
        StatusMessage = $"Создана группа: {vm.Title}";
    }

    public void DeleteSelected()
    {
        if (SelectedNode != null)
        {
            var nodeToDelete = SelectedNode;
            var connsToRemove = Connections.Where(c => c.Source.Node == nodeToDelete || c.Target.Node == nodeToDelete).ToList();
            foreach (var c in connsToRemove) Connections.Remove(c);
            Nodes.Remove(nodeToDelete);
            SelectedNode = Nodes.FirstOrDefault();
            StatusMessage = $"Удален узел: {nodeToDelete.Title}";
        }
        else if (SelectedGroup != null)
        {
            var grpToDelete = SelectedGroup;
            foreach (var n in Nodes.Where(n => n.GroupId == grpToDelete.Id))
            {
                n.GroupId = null;
            }
            Groups.Remove(grpToDelete);
            SelectedGroup = null;
            StatusMessage = $"Удалена группа: {grpToDelete.Title}";
        }
    }

    public bool TryConnect(ConnectorViewModel source, ConnectorViewModel target)
    {
        if (source == null || target == null || source == target) return false;
        if (source.IsInput == target.IsInput) return false; // Must connect Output to Input
        if (source.Node == target.Node) return false; // Avoid self-loops

        var outPin = !source.IsInput ? source : target;
        var inPin = source.IsInput ? source : target;

        // Check if connection already exists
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

        StatusMessage = ok ? "Тестовое уведомление доставлено в Центр событий!" : "Уведомление отправлено.";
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
                Nodes[i].Model.OrderIndex = i + 1;
            }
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
            if (node != null)
            {
                node.ExecutionState = args.State;
                node.LastError = args.Error;
            }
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
