using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using WindowsStartupManager.Core.Models;
using WindowsStartupManager.Core.Services;

namespace WindowsStartupManager.Core.Engine;

public interface IStartupExecutionEngine
{
    bool IsRunning { get; }
    bool IsPaused { get; }

    Func<StartupNode, CancellationToken, Task<bool>>? UserPromptHandler { get; set; }

    event EventHandler<ExecutionLogEntry>? LogEmitted;
    event EventHandler<(string NodeId, NodeExecutionState State, string? Error)>? NodeStateChanged;
    event EventHandler<double>? OverallProgressChanged;

    Task ExecuteProfileAsync(StartupProfile profile, CancellationToken cancellationToken = default);
    Task<NodeExecutionResult> ExecuteNodeIsolatedAsync(StartupNode node, StartupProfile profile, CancellationToken cancellationToken = default);
    void Pause();
    void Resume();
    void Stop();
}

public class StartupExecutionEngine : IStartupExecutionEngine
{
    private readonly IProcessRunner _processRunner;
    private readonly INotificationService _notificationService;
    private readonly ISystemLoadMonitor _loadMonitor;

    private readonly ManualResetEventSlim _pauseEvent = new(true);
    private CancellationTokenSource? _activeCts;
    private readonly object _stateLock = new();

    public bool IsRunning { get; private set; }
    public bool IsPaused => !_pauseEvent.IsSet;

    public Func<StartupNode, CancellationToken, Task<bool>>? UserPromptHandler { get; set; }

    public event EventHandler<ExecutionLogEntry>? LogEmitted;
    public event EventHandler<(string NodeId, NodeExecutionState State, string? Error)>? NodeStateChanged;
    public event EventHandler<double>? OverallProgressChanged;

    public StartupExecutionEngine(
        IProcessRunner? processRunner = null,
        INotificationService? notificationService = null,
        ISystemLoadMonitor? loadMonitor = null)
    {
        _processRunner = processRunner ?? new WindowsProcessRunner();
        _notificationService = notificationService ?? new WindowsActionCenterNotificationService();
        _loadMonitor = loadMonitor ?? new WindowsSystemLoadMonitor();
    }

    public void Pause()
    {
        _pauseEvent.Reset();
        EmitLog(LogLevel.Info, "План запуска приостановлен (Paused)");
    }

    public void Resume()
    {
        _pauseEvent.Set();
        EmitLog(LogLevel.Info, "План запуска возобновлен (Resumed)");
    }

    public void Stop()
    {
        lock (_stateLock)
        {
            if (_activeCts != null && !_activeCts.IsCancellationRequested)
            {
                _activeCts.Cancel();
                _pauseEvent.Set();
                EmitLog(LogLevel.Warning, "Запрошена остановка выполнения плана запуска...");
            }
        }
    }

    public async Task<NodeExecutionResult> ExecuteNodeIsolatedAsync(StartupNode node, StartupProfile profile, CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        using var semaphore = new SemaphoreSlim(Math.Max(1, profile.LoadSettings.MaxConcurrentProcesses));
        var nodesById = profile.Nodes.ToDictionary(n => n.Id);
        var groupsById = profile.Groups.ToDictionary(g => g.Id);
        var receivedSignals = new ConcurrentDictionary<string, ConcurrentDictionary<string, string>>();
        var executedNodes = new ConcurrentHashSet<string>();
        var skippedNodes = new ConcurrentHashSet<string>();

        node.ExecutionState = NodeExecutionState.Running;
        node.LastError = null;
        NotifyState(node.Id, NodeExecutionState.Running);
        EmitLog(LogLevel.Info, $"Тестовый запуск узла: \"{node.Title}\" ({node.Type})", node.Id, node.Title);

        NodeExecutionResult result;
        try
        {
            result = await ExecuteSingleNodeAsync(
                node,
                profile,
                nodesById,
                groupsById,
                receivedSignals,
                executedNodes,
                skippedNodes,
                semaphore,
                _ => Task.CompletedTask,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            result = NodeExecutionResult.Failure(node.Id, ex.Message);
        }
        finally
        {
            sw.Stop();
            node.ExecutionDurationMs = sw.ElapsedMilliseconds;
        }

        node.ExecutionState = result.State;
        node.LastError = result.IsSuccess ? null : result.Message;
        NotifyState(node.Id, result.State, node.LastError);
        EmitLog(result.IsSuccess ? LogLevel.Info : LogLevel.Error, $"Тест узла \"{node.Title}\" завершен за {sw.ElapsedMilliseconds} ms: {result.Message}", node.Id, node.Title);
        return result;
    }

    public async Task ExecuteProfileAsync(StartupProfile profile, CancellationToken cancellationToken = default)
    {
        lock (_stateLock)
        {
            if (IsRunning)
            {
                throw new InvalidOperationException("План запуска уже выполняется.");
            }
            IsRunning = true;
            _activeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _pauseEvent.Set();
        }

        var token = _activeCts.Token;
        var sw = Stopwatch.StartNew();
        int maxConcurrency = Math.Max(1, profile.LoadSettings.MaxConcurrentProcesses);
        using var concurrencySemaphore = new SemaphoreSlim(maxConcurrency, maxConcurrency);

        EmitLog(LogLevel.Info, $"=== Старт выполнения профиля: \"{profile.Name}\" ({profile.Nodes.Count} нод, лимит потоков: {maxConcurrency}) ===");

        // Reset runtime states
        foreach (var node in profile.Nodes)
        {
            node.ExecutionState = NodeExecutionState.Idle;
            node.LastError = null;
            node.ExecutionDurationMs = 0;
            node.CurrentIteration = 0;
            node.LastOutput = null;
            NotifyState(node.Id, NodeExecutionState.Idle);
        }

        try
        {
            var nodesById = profile.Nodes.ToDictionary(n => n.Id);
            var groupsById = profile.Groups.ToDictionary(g => g.Id);

            // NodeId -> ConcurrentDictionary<ConnectionId, OutputPortActivated>
            var receivedSignals = new ConcurrentDictionary<string, ConcurrentDictionary<string, string>>();
            var skippedNodes = new ConcurrentHashSet<string>();
            var executedNodes = new ConcurrentHashSet<string>();
            var executedGroupDelays = new ConcurrentHashSet<string>();

            int totalNodesCount = profile.Nodes.Count;
            int completedCount = 0;

            void ReportProgress()
            {
                int c = Interlocked.Increment(ref completedCount);
                double pct = totalNodesCount > 0 ? (double)c / totalNodesCount * 100.0 : 100.0;
                OverallProgressChanged?.Invoke(this, Math.Min(100.0, pct));
            }

            var rootNodes = profile.GetRootNodes().ToList();
            if (rootNodes.Count == 0 && profile.Nodes.Count > 0)
            {
                EmitLog(LogLevel.Warning, "В графе не найдено начальных нод без входящих связей! Запуск с первой ноды профиля.");
                rootNodes = [profile.Nodes[0]];
            }

            var activeTasks = new List<Task>();
            foreach (var root in rootNodes)
            {
                activeTasks.Add(RunNodeChainAsync(root));
            }

            async Task RunNodeChainAsync(StartupNode node)
            {
                token.ThrowIfCancellationRequested();

                // Wait if paused without starving caller
                if (!_pauseEvent.IsSet)
                {
                    await Task.Run(() => _pauseEvent.Wait(token), token).ConfigureAwait(false);
                }

                // Check parent group state
                if (!string.IsNullOrEmpty(node.GroupId) && groupsById.TryGetValue(node.GroupId, out var group))
                {
                    if (!group.IsEnabled)
                    {
                        if (skippedNodes.Add(node.Id))
                        {
                            EmitLog(LogLevel.Info, $"Нода [{node.Title}] пропущена: группа \"{group.Title}\" отключена.", node.Id, node.Title);
                            node.ExecutionState = NodeExecutionState.Skipped;
                            NotifyState(node.Id, NodeExecutionState.Skipped);
                            ReportProgress();
                            await PropagateSkippedBranchAsync(node).ConfigureAwait(false);
                        }
                        return;
                    }

                    if (group.GroupDelayMs > 0 && executedGroupDelays.Add(group.Id))
                    {
                        EmitLog(LogLevel.Info, $"Задержка группы [{group.Title}]: {group.GroupDelayMs} ms...", node.Id, node.Title);
                        await Task.Delay(group.GroupDelayMs, token).ConfigureAwait(false);
                    }
                }

                if (!node.IsEnabled)
                {
                    if (skippedNodes.Add(node.Id))
                    {
                        EmitLog(LogLevel.Info, $"Нода [{node.Title}] пропущена: отключена пользователем.", node.Id, node.Title);
                        node.ExecutionState = NodeExecutionState.Skipped;
                        NotifyState(node.Id, NodeExecutionState.Skipped);
                        ReportProgress();
                        await PropagateSkippedBranchAsync(node).ConfigureAwait(false);
                    }
                    return;
                }

                // Check multi-input readiness
                var incomingConnections = profile.GetIncomingConnections(node.Id).ToList();
                if (incomingConnections.Count > 0)
                {
                    var signals = receivedSignals.GetOrAdd(node.Id, _ => new ConcurrentDictionary<string, string>());

                    if (node.Type == StartupNodeType.Gate)
                    {
                        // Gate evaluates once all incoming connections have reported a signal (active, Inactive, or Skipped)
                        if (node.MultiInputMode == MultiInputMode.WaitAll && !incomingConnections.All(c => signals.ContainsKey(c.Id)))
                        {
                            node.ExecutionState = NodeExecutionState.WaitingDependencies;
                            NotifyState(node.Id, NodeExecutionState.WaitingDependencies);
                            return;
                        }
                    }
                    else if (node.MultiInputMode == MultiInputMode.WaitAll)
                    {
                        // If any incoming connection is already marked Skipped/Inactive, WaitAll can never be satisfied
                        if (incomingConnections.Any(c => signals.TryGetValue(c.Id, out var s) && (s == "Skipped" || s == "Inactive")))
                        {
                            await SkipUnreachableBranchAsync(node).ConfigureAwait(false);
                            return;
                        }

                        bool allSatisfied = incomingConnections.All(c => signals.ContainsKey(c.Id));
                        if (!allSatisfied)
                        {
                            node.ExecutionState = NodeExecutionState.WaitingDependencies;
                            NotifyState(node.Id, NodeExecutionState.WaitingDependencies);
                            return;
                        }
                    }
                    else if (node.MultiInputMode == MultiInputMode.WaitAny)
                    {
                        // For WaitAny: check if we have at least one valid active signal
                        bool hasActiveSignal = incomingConnections.Any(c =>
                            signals.TryGetValue(c.Id, out var s) && s != "Skipped" && s != "Inactive");

                        if (!hasActiveSignal)
                        {
                            // If all incoming connections have resolved to Skipped/Inactive, skip this node
                            if (incomingConnections.All(c => signals.ContainsKey(c.Id)))
                            {
                                await SkipUnreachableBranchAsync(node).ConfigureAwait(false);
                            }
                            else
                            {
                                node.ExecutionState = NodeExecutionState.WaitingDependencies;
                                NotifyState(node.Id, NodeExecutionState.WaitingDependencies);
                            }
                            return;
                        }
                    }
                }

                if (!executedNodes.Add(node.Id))
                {
                    // Already executed (guards against multiple triggers under WaitAny)
                    return;
                }

                // Execute the node
                NodeExecutionResult result;
                var nodeSw = Stopwatch.StartNew();
                try
                {
                    node.ExecutionState = NodeExecutionState.Running;
                    NotifyState(node.Id, NodeExecutionState.Running);
                    EmitLog(LogLevel.Info, $"Запуск ноды: \"{node.Title}\" ({node.Type})", node.Id, node.Title);

                    result = await ExecuteSingleNodeAsync(
                        node,
                        profile,
                        nodesById,
                        groupsById,
                        receivedSignals,
                        executedNodes,
                        skippedNodes,
                        concurrencySemaphore,
                        RunNodeChainAsync,
                        token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    result = NodeExecutionResult.Failure(node.Id, ex.Message);
                }
                finally
                {
                    nodeSw.Stop();
                    node.ExecutionDurationMs = nodeSw.ElapsedMilliseconds;
                }

                node.ExecutionState = result.State;
                node.LastError = result.IsSuccess ? null : result.Message;
                NotifyState(node.Id, result.State, result.Message);
                ReportProgress();

                if (result.IsSuccess)
                {
                    EmitLog(LogLevel.Info, $"Нода \"{node.Title}\" завершена успешно ({nodeSw.ElapsedMilliseconds} ms)", node.Id, node.Title);
                }
                else
                {
                    EmitLog(LogLevel.Error, $"Ошибка в ноде \"{node.Title}\": {result.Message}", node.Id, node.Title);
                    if (node.FailGraphOnError)
                    {
                        throw new InvalidOperationException($"Критический сбой ноды \"{node.Title}\": {result.Message}");
                    }
                }

                // Propagate to outgoing connections based on activated output port
                var outgoing = profile.GetOutgoingConnections(node.Id).ToList();
                var downstreamTasks = new List<Task>();

                // If node is part of a Sequential group, trigger the next node in that group
                if (!string.IsNullOrEmpty(node.GroupId) &&
                    groupsById.TryGetValue(node.GroupId, out var parentGroup) &&
                    parentGroup.ExecutionMode == GroupExecutionMode.Sequential)
                {
                    var orderedGroupNodes = profile.Nodes
                        .Where(n => n.GroupId == parentGroup.Id)
                        .OrderBy(n => n.OrderIndex)
                        .ThenBy(n => n.Id, StringComparer.Ordinal)
                        .ToList();

                    int currentIdx = orderedGroupNodes.FindIndex(n => n.Id == node.Id);
                    var nextInGroup = (currentIdx >= 0 && currentIdx + 1 < orderedGroupNodes.Count)
                        ? orderedGroupNodes[currentIdx + 1]
                        : null;

                    if (nextInGroup != null && !executedNodes.Contains(nextInGroup.Id) && !skippedNodes.Contains(nextInGroup.Id))
                    {
                        downstreamTasks.Add(RunNodeChainAsync(nextInGroup));
                    }
                }

                foreach (var conn in outgoing)
                {
                    if (!nodesById.TryGetValue(conn.TargetNodeId, out var targetNode))
                    {
                        continue;
                    }

                    bool matchesPort = false;
                    if (node.Type == StartupNodeType.Condition)
                    {
                        matchesPort = string.Equals(conn.SourcePort, result.OutputPort, StringComparison.OrdinalIgnoreCase);
                    }
                    else if (node.Type == StartupNodeType.Loop)
                    {
                        if (string.Equals(conn.SourcePort, "LoopBody", StringComparison.OrdinalIgnoreCase))
                        {
                            // LoopBody was already executed during loop iterations
                            continue;
                        }

                        matchesPort = string.Equals(conn.SourcePort, "Completed", StringComparison.OrdinalIgnoreCase) ||
                                      string.Equals(conn.SourcePort, "Output", StringComparison.OrdinalIgnoreCase);
                    }
                    else if (node.Type == StartupNodeType.Gate)
                    {
                        matchesPort = string.Equals(conn.SourcePort, result.OutputPort, StringComparison.OrdinalIgnoreCase) ||
                                      (string.Equals(result.OutputPort, "Output", StringComparison.OrdinalIgnoreCase) && string.Equals(conn.SourcePort, "Success", StringComparison.OrdinalIgnoreCase));
                    }
                    else
                    {
                        if (result.IsSuccess && (conn.SourcePort == "Output" || conn.SourcePort == "Success"))
                        {
                            matchesPort = true;
                        }
                        else if (!result.IsSuccess && conn.SourcePort == "Failure")
                        {
                            matchesPort = true;
                        }
                    }

                    var targetSignals = receivedSignals.GetOrAdd(targetNode.Id, _ => new ConcurrentDictionary<string, string>());

                    if (matchesPort)
                    {
                        targetSignals[conn.Id] = conn.SourcePort;
                        downstreamTasks.Add(RunNodeChainAsync(targetNode));
                    }
                    else
                    {
                        targetSignals[conn.Id] = "Inactive";
                        if (targetNode.Type == StartupNodeType.Gate)
                        {
                            downstreamTasks.Add(RunNodeChainAsync(targetNode));
                        }
                        else if (targetNode.MultiInputMode == MultiInputMode.WaitAll)
                        {
                            downstreamTasks.Add(SkipUnreachableBranchAsync(targetNode));
                        }
                        else
                        {
                            // WaitAny: check if all inputs are now Inactive/Skipped
                            var targetIncoming = profile.GetIncomingConnections(targetNode.Id).ToList();
                            if (targetIncoming.All(c => targetSignals.TryGetValue(c.Id, out var s) && (s == "Inactive" || s == "Skipped")))
                            {
                                downstreamTasks.Add(SkipUnreachableBranchAsync(targetNode));
                            }
                        }
                    }
                }

                await Task.WhenAll(downstreamTasks).ConfigureAwait(false);
            }

            async Task PropagateSkippedBranchAsync(StartupNode node)
            {
                var outgoing = profile.GetOutgoingConnections(node.Id);
                var tasks = new List<Task>();
                foreach (var conn in outgoing)
                {
                    if (nodesById.TryGetValue(conn.TargetNodeId, out var target))
                    {
                        var targetSignals = receivedSignals.GetOrAdd(target.Id, _ => new ConcurrentDictionary<string, string>());
                        targetSignals[conn.Id] = "Skipped";

                        if (target.Type == StartupNodeType.Gate)
                        {
                            tasks.Add(RunNodeChainAsync(target));
                        }
                        else if (target.MultiInputMode == MultiInputMode.WaitAll)
                        {
                            tasks.Add(SkipUnreachableBranchAsync(target));
                        }
                        else
                        {
                            var targetIncoming = profile.GetIncomingConnections(target.Id).ToList();
                            if (targetIncoming.All(c => targetSignals.TryGetValue(c.Id, out var s) && (s == "Inactive" || s == "Skipped")))
                            {
                                tasks.Add(SkipUnreachableBranchAsync(target));
                            }
                        }
                    }
                }
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }

            async Task SkipUnreachableBranchAsync(StartupNode node)
            {
                if (node.Type == StartupNodeType.Gate || executedNodes.Contains(node.Id))
                {
                    return;
                }
                if (skippedNodes.Add(node.Id))
                {
                    node.ExecutionState = NodeExecutionState.Skipped;
                    NotifyState(node.Id, NodeExecutionState.Skipped);
                    EmitLog(LogLevel.Info, $"Нода [{node.Title}] пропущена (неактивная ветвь)", node.Id, node.Title);
                    ReportProgress();
                    await PropagateSkippedBranchAsync(node).ConfigureAwait(false);
                }
            }

            await Task.WhenAll(activeTasks).ConfigureAwait(false);

            sw.Stop();
            EmitLog(LogLevel.Info, $"=== Выполнение профиля \"{profile.Name}\" завершено за {sw.ElapsedMilliseconds} ms ===");
        }
        catch (OperationCanceledException)
        {
            EmitLog(LogLevel.Warning, "Выполнение плана запуска было отменено.");
        }
        catch (Exception ex)
        {
            EmitLog(LogLevel.Error, $"Критическая ошибка выполнения плана запуска: {ex.Message}");
            throw;
        }
        finally
        {
            lock (_stateLock)
            {
                IsRunning = false;
                _activeCts?.Dispose();
                _activeCts = null;
            }
        }
    }

    private async Task<NodeExecutionResult> ExecuteSingleNodeAsync(
        StartupNode node,
        StartupProfile profile,
        Dictionary<string, StartupNode> nodesById,
        Dictionary<string, NodeGroup> groupsById,
        ConcurrentDictionary<string, ConcurrentDictionary<string, string>> receivedSignals,
        ConcurrentHashSet<string> executedNodes,
        ConcurrentHashSet<string> skippedNodes,
        SemaphoreSlim concurrencySemaphore,
        Func<StartupNode, Task> runNodeChainAsync,
        CancellationToken token)
    {
        switch (node.Type)
        {
            case StartupNodeType.Delay:
                int delay = Math.Max(0, node.DelayMilliseconds);
                EmitLog(LogLevel.Info, $"Пауза {delay} ms...", node.Id, node.Title);
                await Task.Delay(delay, token).ConfigureAwait(false);
                return NodeExecutionResult.Success(node.Id, "Output", $"Задержка {delay} ms завершена.");

            case StartupNodeType.Notification:
                EmitLog(LogLevel.Info, $"Отправка уведомления: \"{node.NotificationTitle}\"", node.Id, node.Title);
                bool sent = await _notificationService.SendNotificationAsync(
                    node.NotificationTitle,
                    node.NotificationMessage,
                    node.NotificationSeverity,
                    node.NotificationSilent,
                    token).ConfigureAwait(false);
                return NodeExecutionResult.Success(node.Id, "Output", sent ? "Уведомление доставлено в Центр событий" : "Отправлено");

            case StartupNodeType.LoadGuard:
                return await ExecuteLoadGuardAsync(node, token).ConfigureAwait(false);

            case StartupNodeType.Condition:
                return await ExecuteConditionNodeAsync(node, profile, nodesById, token).ConfigureAwait(false);

            case StartupNodeType.Loop:
                return await ExecuteLoopNodeAsync(node, profile, nodesById, receivedSignals, executedNodes, skippedNodes, runNodeChainAsync, token).ConfigureAwait(false);

            case StartupNodeType.Process:
                NodeGroup? parentGroup = !string.IsNullOrEmpty(node.GroupId) && groupsById.TryGetValue(node.GroupId, out var g) ? g : null;
                return await ExecuteProcessWithThrottlingAsync(node, parentGroup, profile.LoadSettings, concurrencySemaphore, token).ConfigureAwait(false);

            case StartupNodeType.Gate:
                return ExecuteGateNode(node, profile, nodesById, receivedSignals);

            case StartupNodeType.UserPrompt:
                if (UserPromptHandler != null)
                {
                    EmitLog(LogLevel.Info, $"Ожидание ответа пользователя: \"{node.PromptQuestion}\"...", node.Id, node.Title);
                    bool accepted = await UserPromptHandler(node, token).ConfigureAwait(false);
                    return accepted
                        ? NodeExecutionResult.Success(node.Id, "Output", "Подтверждено пользователем")
                        : NodeExecutionResult.Failure(node.Id, "Отклонено пользователем");
                }

                EmitLog(LogLevel.Info, $"Запрос пользователя: \"{node.PromptQuestion}\" (авто-выбор: {node.PromptDefaultAccept})", node.Id, node.Title);
                return node.PromptDefaultAccept
                    ? NodeExecutionResult.Success(node.Id, "Output", "Подтверждено")
                    : NodeExecutionResult.Failure(node.Id, "Отклонено по умолчанию");

            default:
                return NodeExecutionResult.Success(node.Id, "Output");
        }
    }

    private NodeExecutionResult ExecuteGateNode(
        StartupNode node,
        StartupProfile profile,
        Dictionary<string, StartupNode> nodesById,
        ConcurrentDictionary<string, ConcurrentDictionary<string, string>> receivedSignals)
    {
        var incoming = profile.GetIncomingConnections(node.Id).ToList();
        bool passed = false;

        if (incoming.Count == 0)
        {
            passed = true;
        }
        else
        {
            receivedSignals.TryGetValue(node.Id, out var signals);

            bool IsInputTrue(NodeConnection c)
            {
                return signals != null &&
                       signals.TryGetValue(c.Id, out var sig) &&
                       string.Equals(sig, c.SourcePort, StringComparison.OrdinalIgnoreCase) &&
                       nodesById.TryGetValue(c.SourceNodeId, out var src) &&
                       src.ExecutionState == NodeExecutionState.Succeeded;
            }

            switch (node.GateType)
            {
                case GateType.And:
                    passed = incoming.All(IsInputTrue);
                    break;
                case GateType.Or:
                    passed = incoming.Any(IsInputTrue);
                    break;
                case GateType.Xor:
                    passed = incoming.Count(IsInputTrue) == 1;
                    break;
                case GateType.Not:
                    passed = !incoming.Any(IsInputTrue);
                    break;
            }
        }

        string branch = passed ? "Output" : "Failure";
        EmitLog(LogLevel.Info, $"Логический шлюз [{node.Title}] ({node.GateType}): результат = {passed} -> ветвь [{branch}]", node.Id, node.Title);

        return new NodeExecutionResult
        {
            NodeId = node.Id,
            IsSuccess = true,
            State = NodeExecutionState.Succeeded,
            OutputPort = branch,
            Message = $"Логический шлюз {node.GateType} сработал: {passed}"
        };
    }

    private async Task<NodeExecutionResult> ExecuteLoadGuardAsync(StartupNode node, CancellationToken token)
    {
        int maxWait = Math.Max(1, node.CooldownWaitSeconds);
        var sw = Stopwatch.StartNew();

        EmitLog(LogLevel.Info, $"Контроль нагрузки: ожидание CPU <= {node.MaxCpuPercent}% и RAM >= {node.MinRamMb} MB...", node.Id, node.Title);

        while (sw.Elapsed.TotalSeconds < maxWait)
        {
            token.ThrowIfCancellationRequested();
            var snap = await _loadMonitor.GetCurrentSnapshotAsync(token).ConfigureAwait(false);

            if (snap.CpuUsagePercent <= node.MaxCpuPercent && snap.AvailableRamMb >= node.MinRamMb)
            {
                EmitLog(LogLevel.Info, $"Нагрузка в норме: CPU {snap.CpuUsagePercent:F1}%, RAM доступно {snap.AvailableRamMb} MB", node.Id, node.Title);
                return NodeExecutionResult.Success(node.Id, "Output", $"Нагрузка безопасна: CPU {snap.CpuUsagePercent}%, RAM {snap.AvailableRamMb}MB");
            }

            EmitLog(LogLevel.Info, $"Текущая нагрузка высока: CPU {snap.CpuUsagePercent:F1}%, RAM {snap.AvailableRamMb} MB. Ожидание снижения...", node.Id, node.Title);
            await Task.Delay(500, token).ConfigureAwait(false);
        }

        EmitLog(LogLevel.Warning, $"Таймаут контроля нагрузки ({maxWait}s)! Запуск разрешен принудительно.", node.Id, node.Title);
        return NodeExecutionResult.Success(node.Id, "Output", "Таймаут ожидания спада нагрузки (запуск продолжен)");
    }

    public async Task<bool> EvaluateConditionAsync(
        StartupNode node,
        CancellationToken token,
        StartupProfile? profile = null,
        Dictionary<string, StartupNode>? nodesById = null)
    {
        bool result = false;

        switch (node.ConditionType)
        {
            case ConditionType.InternetAvailable:
                result = await CheckInternetConnectivityAsync(token).ConfigureAwait(false);
                break;

            case ConditionType.ProcessRunning:
                string procName = Path.GetFileNameWithoutExtension(node.ConditionTarget ?? string.Empty).Trim();
                result = !string.IsNullOrEmpty(procName) && Process.GetProcessesByName(procName).Length > 0;
                break;

            case ConditionType.PathExists:
                string path = Environment.ExpandEnvironmentVariables(node.ConditionTarget ?? string.Empty);
                result = File.Exists(path) || Directory.Exists(path);
                break;

            case ConditionType.CpuBelow:
                var snap = _loadMonitor.GetCurrentSnapshot();
                double threshold = double.TryParse(node.ConditionValue, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out double c) ? c : 80.0;
                result = snap.CpuUsagePercent < threshold;
                break;

            case ConditionType.RamAvailableAbove:
                var ramSnap = _loadMonitor.GetCurrentSnapshot();
                long ramThreshold = long.TryParse(node.ConditionValue, out long r) ? r : 1024;
                result = ramSnap.AvailableRamMb > ramThreshold;
                break;

            case ConditionType.EnvironmentVariable:
                string? envVal = Environment.GetEnvironmentVariable(node.ConditionTarget ?? string.Empty);
                result = string.Equals(envVal, node.ConditionValue, StringComparison.OrdinalIgnoreCase);
                break;

            case ConditionType.DayOfWeek:
                result = DateTime.Now.DayOfWeek.ToString().Equals(node.ConditionValue?.Trim(), StringComparison.OrdinalIgnoreCase);
                break;

            case ConditionType.ExitCodeSuccess:
                if (profile != null && nodesById != null)
                {
                    var preds = profile.GetIncomingConnections(node.Id)
                        .Select(conn => nodesById.TryGetValue(conn.SourceNodeId, out var p) ? p : null)
                        .Where(p => p != null)
                        .ToList();
                    result = preds.Count == 0 || preds.All(p => p!.ExecutionState == NodeExecutionState.Succeeded);
                }
                else
                {
                    result = true;
                }
                break;
        }

        if (node.InvertCondition)
        {
            result = !result;
        }

        return result;
    }

    private async Task<NodeExecutionResult> ExecuteConditionNodeAsync(
        StartupNode node,
        StartupProfile profile,
        Dictionary<string, StartupNode> nodesById,
        CancellationToken token)
    {
        bool result = await EvaluateConditionAsync(node, token, profile, nodesById).ConfigureAwait(false);
        string branch = result ? "True" : "False";
        EmitLog(LogLevel.Info, $"Результат условия: {result} -> переход по ветви [{branch}]", node.Id, node.Title);

        return new NodeExecutionResult
        {
            NodeId = node.Id,
            IsSuccess = true,
            State = NodeExecutionState.Succeeded,
            OutputPort = branch,
            Message = $"Condition evaluated to {result}"
        };
    }

    private async Task<NodeExecutionResult> ExecuteLoopNodeAsync(
        StartupNode node,
        StartupProfile profile,
        Dictionary<string, StartupNode> nodesById,
        ConcurrentDictionary<string, ConcurrentDictionary<string, string>> receivedSignals,
        ConcurrentHashSet<string> executedNodes,
        ConcurrentHashSet<string> skippedNodes,
        Func<StartupNode, Task> runNodeChainAsync,
        CancellationToken token)
    {
        int maxIters = Math.Max(1, node.LoopMaxIterations);
        int delay = Math.Max(0, node.LoopDelayMs);

        var bodyConnections = profile.GetOutgoingConnections(node.Id)
            .Where(c => string.Equals(c.SourcePort, "LoopBody", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var loopBodyNodes = new HashSet<string>();
        if (bodyConnections.Count > 0)
        {
            var queue = new Queue<string>();
            foreach (var bc in bodyConnections)
            {
                queue.Enqueue(bc.TargetNodeId);
            }
            while (queue.Count > 0)
            {
                var cur = queue.Dequeue();
                if (loopBodyNodes.Add(cur))
                {
                    foreach (var outgoing in profile.GetOutgoingConnections(cur))
                    {
                        if (outgoing.TargetNodeId != node.Id && !loopBodyNodes.Contains(outgoing.TargetNodeId))
                        {
                            queue.Enqueue(outgoing.TargetNodeId);
                        }
                    }
                }
            }
        }

        EmitLog(LogLevel.Info, $"Цикл [{node.Title}] ({node.LoopType}): максимум {maxIters} итераций, шаг {delay} ms", node.Id, node.Title);

        for (int i = 1; i <= maxIters; i++)
        {
            token.ThrowIfCancellationRequested();
            node.CurrentIteration = i;
            NotifyState(node.Id, NodeExecutionState.Running);

            EmitLog(LogLevel.Info, $"Цикл [{node.Title}]: итерация #{i}/{maxIters}", node.Id, node.Title);

            if (node.LoopType == LoopType.WhileCondition)
            {
                bool cond = await EvaluateConditionAsync(node, token, profile, nodesById).ConfigureAwait(false);
                if (!cond)
                {
                    EmitLog(LogLevel.Info, $"Цикл [{node.Title}]: условие продолжения ложно, выход из цикла.", node.Id, node.Title);
                    break;
                }
            }

            if (delay > 0 && i > 1)
            {
                await Task.Delay(delay, token).ConfigureAwait(false);
            }

            if (bodyConnections.Count > 0)
            {
                foreach (var bodyNodeId in loopBodyNodes)
                {
                    if (nodesById.TryGetValue(bodyNodeId, out var bodyNode))
                    {
                        bodyNode.ExecutionState = NodeExecutionState.Idle;
                        NotifyState(bodyNode.Id, NodeExecutionState.Idle);
                    }
                    executedNodes.Remove(bodyNodeId);
                    skippedNodes.Remove(bodyNodeId);
                    receivedSignals.TryRemove(bodyNodeId, out _);
                }

                var iterationTasks = new List<Task>();
                foreach (var bc in bodyConnections)
                {
                    if (nodesById.TryGetValue(bc.TargetNodeId, out var target))
                    {
                        var targetSignals = receivedSignals.GetOrAdd(target.Id, _ => new ConcurrentDictionary<string, string>());
                        targetSignals[bc.Id] = "LoopBody";
                        iterationTasks.Add(runNodeChainAsync(target));
                    }
                }

                await Task.WhenAll(iterationTasks).ConfigureAwait(false);

                if (node.LoopType == LoopType.RetryUntilSuccess)
                {
                    bool allSucceeded = bodyConnections.All(c =>
                        nodesById.TryGetValue(c.TargetNodeId, out var t) && t.ExecutionState == NodeExecutionState.Succeeded);

                    if (allSucceeded && node.LoopBreakOnSuccess)
                    {
                        EmitLog(LogLevel.Info, $"Цикл с повторами [{node.Title}] завершен успешно на итерации #{i}", node.Id, node.Title);
                        break;
                    }
                }
            }
            else
            {
                if (node.LoopType == LoopType.RetryUntilSuccess && node.LoopBreakOnSuccess)
                {
                    break;
                }
            }
        }

        return NodeExecutionResult.Success(node.Id, "Completed", $"Цикл завершен ({node.CurrentIteration} итераций)");
    }

    private async Task<NodeExecutionResult> ExecuteProcessWithThrottlingAsync(
        StartupNode node,
        NodeGroup? group,
        LoadSettings loadSettings,
        SemaphoreSlim concurrencySemaphore,
        CancellationToken token)
    {
        bool shouldThrottle = loadSettings.EnableLoadThrottling || (group != null && group.Throttled);

        if (shouldThrottle)
        {
            await concurrencySemaphore.WaitAsync(token).ConfigureAwait(false);
        }

        try
        {
            if (shouldThrottle)
            {
                var snap = _loadMonitor.GetCurrentSnapshot();
                bool cpuHigh = snap.CpuUsagePercent > loadSettings.MaxCpuThresholdPercent;
                bool ramLow = snap.TotalRamMb > 0 && snap.AvailableRamMb < loadSettings.MinAvailableRamMb;

                if (cpuHigh || ramLow)
                {
                    EmitLog(LogLevel.Info, $"Троттлинг: CPU {snap.CpuUsagePercent:F1}% (порог {loadSettings.MaxCpuThresholdPercent}%), RAM {snap.AvailableRamMb} MB. Ожидание спада...", node.Id, node.Title);
                    int waitedIterations = 0;
                    int maxChecks = Math.Max(1, loadSettings.MaxCooldownWaitSeconds);
                    while (waitedIterations < maxChecks)
                    {
                        await Task.Delay(Math.Max(10, loadSettings.LoadCheckIntervalMs), token).ConfigureAwait(false);
                        waitedIterations++;
                        var newSnap = _loadMonitor.GetCurrentSnapshot();
                        bool newCpuOk = newSnap.CpuUsagePercent <= loadSettings.MaxCpuThresholdPercent;
                        bool newRamOk = newSnap.TotalRamMb == 0 || newSnap.AvailableRamMb >= loadSettings.MinAvailableRamMb;
                        if (newCpuOk && newRamOk)
                        {
                            EmitLog(LogLevel.Info, $"Ресурсы стабилизировались (CPU {newSnap.CpuUsagePercent:F1}%, RAM {newSnap.AvailableRamMb} MB). Запуск продолжается.", node.Id, node.Title);
                            break;
                        }
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(node.ExecutablePath))
            {
                return NodeExecutionResult.Success(node.Id, "Output", "Команда не указана (пустой узел)");
            }

            EmitLog(LogLevel.Info, $"Запуск процесса: \"{node.ExecutablePath}\" {node.Arguments}", node.Id, node.Title);

            var result = await _processRunner.RunProcessAsync(
                node.ExecutablePath,
                node.Arguments,
                node.WorkingDirectory,
                node.RunAsAdmin,
                node.WindowMode,
                node.WaitForExit,
                node.TimeoutSeconds,
                token).ConfigureAwait(false);

            if (shouldThrottle && loadSettings.StaggerDelayMilliseconds > 0)
            {
                await Task.Delay(loadSettings.StaggerDelayMilliseconds, token).ConfigureAwait(false);
            }

            if (node.WaitForExit && result.ExitCode != node.ExpectedExitCode)
            {
                return NodeExecutionResult.Failure(node.Id, $"Код возврата {result.ExitCode} (ожидался {node.ExpectedExitCode}): {result.StandardError}", result.ExitCode, result.ElapsedMilliseconds);
            }

            return NodeExecutionResult.Success(node.Id, "Output", $"Процесс завершен (код {result.ExitCode})", result.ElapsedMilliseconds);
        }
        finally
        {
            if (shouldThrottle)
            {
                concurrencySemaphore.Release();
            }
        }
    }

    private static async Task<bool> CheckInternetConnectivityAsync(CancellationToken token)
    {
        try
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync("8.8.8.8", 2000).ConfigureAwait(false);
            if (reply.Status == IPStatus.Success)
            {
                return true;
            }
        }
        catch { }

        try
        {
            using var client = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            var response = await client.GetAsync("https://www.google.com/generate_204", token).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    private void EmitLog(LogLevel level, string message, string? nodeId = null, string? nodeTitle = null)
    {
        LogEmitted?.Invoke(this, new ExecutionLogEntry
        {
            Level = level,
            Message = message,
            NodeId = nodeId,
            NodeTitle = nodeTitle,
            Timestamp = DateTime.Now
        });
    }

    private void NotifyState(string nodeId, NodeExecutionState state, string? error = null)
    {
        NodeStateChanged?.Invoke(this, (nodeId, state, error));
    }
}

internal class ConcurrentHashSet<T> : IEnumerable<T> where T : notnull
{
    private readonly ConcurrentDictionary<T, byte> _dict = new();

    public bool Add(T item) => _dict.TryAdd(item, 0);
    public bool Contains(T item) => _dict.ContainsKey(item);
    public bool Remove(T item) => _dict.TryRemove(item, out _);
    public void Clear() => _dict.Clear();
    public IEnumerator<T> GetEnumerator() => _dict.Keys.GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}