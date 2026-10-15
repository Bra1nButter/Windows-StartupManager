using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.NetworkInformation;
using WindowsStartupManager.Core.Models;
using WindowsStartupManager.Core.Services;

namespace WindowsStartupManager.Core.Engine;

public interface IStartupExecutionEngine
{
    bool IsRunning { get; }
    bool IsPaused { get; }

    event EventHandler<ExecutionLogEntry>? LogEmitted;
    event EventHandler<(string NodeId, NodeExecutionState State, string? Error)>? NodeStateChanged;
    event EventHandler<double>? OverallProgressChanged;

    Task ExecuteProfileAsync(StartupProfile profile, CancellationToken cancellationToken = default);
    void Pause();
    void Resume();
    void Stop();
}

public class StartupExecutionEngine : IStartupExecutionEngine
{
    private readonly IProcessRunner _processRunner;
    private readonly INotificationService _notificationService;
    private readonly ISystemLoadMonitor _loadMonitor;

    private readonly SemaphoreSlim _concurrencySemaphore = new(2, 2);
    private readonly ManualResetEventSlim _pauseEvent = new(true);
    private CancellationTokenSource? _activeCts;
    private readonly object _stateLock = new();

    public bool IsRunning { get; private set; }
    public bool IsPaused => !_pauseEvent.IsSet;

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

        EmitLog(LogLevel.Info, $"=== Старт выполнения профиля: \"{profile.Name}\" ({profile.Nodes.Count} нод) ===");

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
            // Build dependency mapping
            var nodesById = profile.Nodes.ToDictionary(n => n.Id);
            var groupsById = profile.Groups.ToDictionary(g => g.Id);

            // Incoming signals received for each node: NodeId -> ConcurrentDictionary<ConnectionId, OutputPortActivated>
            var receivedSignals = new ConcurrentDictionary<string, ConcurrentDictionary<string, string>>();
            var skippedNodes = new ConcurrentHashSet<string>();
            var executedNodes = new ConcurrentHashSet<string>();
            var nodeTasks = new ConcurrentDictionary<string, Task>();

            int totalNodesCount = profile.Nodes.Count;
            int completedCount = 0;

            void ReportProgress()
            {
                int c = Interlocked.Increment(ref completedCount);
                double pct = totalNodesCount > 0 ? (double)c / totalNodesCount * 100.0 : 100.0;
                OverallProgressChanged?.Invoke(this, Math.Min(100.0, pct));
            }

            // Identify root nodes (nodes with 0 incoming connections)
            var rootNodes = profile.GetRootNodes().ToList();
            if (rootNodes.Count == 0 && profile.Nodes.Count > 0)
            {
                EmitLog(LogLevel.Warning, "В графе не найдено начальных нод без входящих связей! Запуск всех не связанных нод.");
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

                // Wait if paused
                _pauseEvent.Wait(token);

                // Check parent group state
                if (!string.IsNullOrEmpty(node.GroupId) && groupsById.TryGetValue(node.GroupId, out var group))
                {
                    if (!group.IsEnabled)
                    {
                        EmitLog(LogLevel.Info, $"Нода [{node.Title}] пропущена: группа \"{group.Title}\" отключена.", node.Id, node.Title);
                        node.ExecutionState = NodeExecutionState.Skipped;
                        NotifyState(node.Id, NodeExecutionState.Skipped);
                        skippedNodes.Add(node.Id);
                        ReportProgress();
                        await PropagateSkippedBranchAsync(node).ConfigureAwait(false);
                        return;
                    }

                    if (group.GroupDelayMs > 0)
                    {
                        await Task.Delay(group.GroupDelayMs, token).ConfigureAwait(false);
                    }
                }

                if (!node.IsEnabled)
                {
                    EmitLog(LogLevel.Info, $"Нода [{node.Title}] пропущена: отключена пользователем.", node.Id, node.Title);
                    node.ExecutionState = NodeExecutionState.Skipped;
                    NotifyState(node.Id, NodeExecutionState.Skipped);
                    skippedNodes.Add(node.Id);
                    ReportProgress();
                    await PropagateSkippedBranchAsync(node).ConfigureAwait(false);
                    return;
                }

                // Check multi-input readiness
                var incomingConnections = profile.GetIncomingConnections(node.Id).ToList();
                if (incomingConnections.Count > 0)
                {
                    var signals = receivedSignals.GetOrAdd(node.Id, _ => new ConcurrentDictionary<string, string>());

                    if (node.MultiInputMode == MultiInputMode.WaitAll)
                    {
                        // Check if all active incoming connections have fired
                        bool allSatisfied = incomingConnections.All(c => signals.ContainsKey(c.Id));
                        if (!allSatisfied)
                        {
                            // Not all inputs arrived yet; wait for other predecessor branches
                            node.ExecutionState = NodeExecutionState.WaitingDependencies;
                            NotifyState(node.Id, NodeExecutionState.WaitingDependencies);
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

                    result = await ExecuteSingleNodeAsync(node, profile.LoadSettings, token).ConfigureAwait(false);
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
                node.LastError = result.Message;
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

                foreach (var conn in outgoing)
                {
                    // Check if connection matches the activated output port
                    bool matchesPort = false;
                    if (node.Type == StartupNodeType.Condition)
                    {
                        matchesPort = string.Equals(conn.SourcePort, result.OutputPort, StringComparison.OrdinalIgnoreCase);
                    }
                    else if (node.Type == StartupNodeType.Loop)
                    {
                        matchesPort = string.Equals(conn.SourcePort, result.OutputPort, StringComparison.OrdinalIgnoreCase) ||
                                      (result.OutputPort == "LoopBody" && conn.SourcePort == "LoopBody") ||
                                      (result.OutputPort == "Completed" && conn.SourcePort == "Completed");
                    }
                    else
                    {
                        // Standard node: matches "Output", "Success", or matching custom port
                        if (result.IsSuccess && (conn.SourcePort == "Output" || conn.SourcePort == "Success"))
                        {
                            matchesPort = true;
                        }
                        else if (!result.IsSuccess && conn.SourcePort == "Failure")
                        {
                            matchesPort = true;
                        }
                    }

                    if (matchesPort)
                    {
                        var targetNode = nodesById[conn.TargetNodeId];
                        var targetSignals = receivedSignals.GetOrAdd(targetNode.Id, _ => new ConcurrentDictionary<string, string>());
                        targetSignals[conn.Id] = conn.SourcePort;

                        downstreamTasks.Add(RunNodeChainAsync(targetNode));
                    }
                    else
                    {
                        // Unmatched branch from condition (e.g. False branch when True occurred)
                        // If target node is WaitingDependencies and won't get this signal, check if it should be skipped
                        var targetNode = nodesById[conn.TargetNodeId];
                        if (targetNode.MultiInputMode == MultiInputMode.WaitAll)
                        {
                            // If target requires ALL inputs, but one branch was not taken, skip target!
                            downstreamTasks.Add(SkipUnreachableBranchAsync(targetNode));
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
                        tasks.Add(SkipUnreachableBranchAsync(target));
                    }
                }
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }

            async Task SkipUnreachableBranchAsync(StartupNode node)
            {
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
        LoadSettings loadSettings, 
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
                return await ExecuteConditionNodeAsync(node, token).ConfigureAwait(false);

            case StartupNodeType.Loop:
                return await ExecuteLoopNodeAsync(node, token).ConfigureAwait(false);

            case StartupNodeType.Process:
                return await ExecuteProcessWithThrottlingAsync(node, loadSettings, token).ConfigureAwait(false);

            case StartupNodeType.Gate:
                return NodeExecutionResult.Success(node.Id, "Output", "Логический шлюз пропустил сигнал");

            case StartupNodeType.UserPrompt:
                // Auto-confirm or prompt
                EmitLog(LogLevel.Info, $"Запрос пользователя: \"{node.PromptQuestion}\" (принят автоматически)", node.Id, node.Title);
                return NodeExecutionResult.Success(node.Id, "Output", "Подтверждено");

            default:
                return NodeExecutionResult.Success(node.Id, "Output");
        }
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
            await Task.Delay(1000, token).ConfigureAwait(false);
        }

        EmitLog(LogLevel.Warning, $"Таймаут контроля нагрузки ({maxWait}s)! Запуск разрешен принудительно.", node.Id, node.Title);
        return NodeExecutionResult.Success(node.Id, "Output", "Таймаут ожидания спада нагрузки (запуск продолжен)");
    }

    private async Task<NodeExecutionResult> ExecuteConditionNodeAsync(StartupNode node, CancellationToken token)
    {
        bool result = false;

        switch (node.ConditionType)
        {
            case ConditionType.InternetAvailable:
                result = await CheckInternetConnectivityAsync(token).ConfigureAwait(false);
                break;

            case ConditionType.ProcessRunning:
                string procName = Path.GetFileNameWithoutExtension(node.ConditionTarget).Trim();
                result = Process.GetProcessesByName(procName).Length > 0;
                break;

            case ConditionType.PathExists:
                string path = Environment.ExpandEnvironmentVariables(node.ConditionTarget);
                result = File.Exists(path) || Directory.Exists(path);
                break;

            case ConditionType.CpuBelow:
                var snap = _loadMonitor.GetCurrentSnapshot();
                double threshold = double.TryParse(node.ConditionValue, out double c) ? c : 80.0;
                result = snap.CpuUsagePercent < threshold;
                break;

            case ConditionType.RamAvailableAbove:
                var ramSnap = _loadMonitor.GetCurrentSnapshot();
                long ramThreshold = long.TryParse(node.ConditionValue, out long r) ? r : 1024;
                result = ramSnap.AvailableRamMb > ramThreshold;
                break;

            case ConditionType.EnvironmentVariable:
                string? envVal = Environment.GetEnvironmentVariable(node.ConditionTarget);
                result = string.Equals(envVal, node.ConditionValue, StringComparison.OrdinalIgnoreCase);
                break;

            case ConditionType.DayOfWeek:
                result = DateTime.Now.DayOfWeek.ToString().Equals(node.ConditionValue, StringComparison.OrdinalIgnoreCase);
                break;

            case ConditionType.ExitCodeSuccess:
                result = true;
                break;
        }

        if (node.InvertCondition)
        {
            result = !result;
        }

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

    private async Task<NodeExecutionResult> ExecuteLoopNodeAsync(StartupNode node, CancellationToken token)
    {
        int maxIters = Math.Max(1, node.LoopMaxIterations);
        int delay = Math.Max(0, node.LoopDelayMs);

        EmitLog(LogLevel.Info, $"Цикл ({node.LoopType}): максимум {maxIters} итераций, шаг {delay} ms", node.Id, node.Title);

        for (int i = 1; i <= maxIters; i++)
        {
            token.ThrowIfCancellationRequested();
            node.CurrentIteration = i;

            EmitLog(LogLevel.Info, $"Цикл: итерация #{i}/{maxIters}", node.Id, node.Title);

            if (delay > 0 && i > 1)
            {
                await Task.Delay(delay, token).ConfigureAwait(false);
            }

            if (node.LoopType == LoopType.RetryUntilSuccess)
            {
                // In retry mode, check if condition/action succeeded
                if (node.LoopBreakOnSuccess)
                {
                    break;
                }
            }
        }

        return NodeExecutionResult.Success(node.Id, "Completed", $"Цикл завершен ({maxIters} итераций)");
    }

    private async Task<NodeExecutionResult> ExecuteProcessWithThrottlingAsync(
        StartupNode node, 
        LoadSettings loadSettings, 
        CancellationToken token)
    {
        // 1. Throttling and Concurrency Control
        if (loadSettings.EnableLoadThrottling)
        {
            // Concurrency limit
            await _concurrencySemaphore.WaitAsync(token).ConfigureAwait(false);
        }

        try
        {
            // System CPU load check before launch
            if (loadSettings.EnableLoadThrottling)
            {
                var snap = _loadMonitor.GetCurrentSnapshot();
                if (snap.CpuUsagePercent > loadSettings.MaxCpuThresholdPercent)
                {
                    EmitLog(LogLevel.Info, $"Троттлинг: CPU загружен на {snap.CpuUsagePercent:F1}% (> {loadSettings.MaxCpuThresholdPercent}%). Ожидание спада...", node.Id, node.Title);
                    int waitedSec = 0;
                    while (waitedSec < loadSettings.MaxCooldownWaitSeconds)
                    {
                        await Task.Delay(loadSettings.LoadCheckIntervalMs, token).ConfigureAwait(false);
                        waitedSec++;
                        var newSnap = _loadMonitor.GetCurrentSnapshot();
                        if (newSnap.CpuUsagePercent <= loadSettings.MaxCpuThresholdPercent)
                        {
                            EmitLog(LogLevel.Info, $"CPU остыл до {newSnap.CpuUsagePercent:F1}%. Запуск продолжается.", node.Id, node.Title);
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

            if (loadSettings.StaggerDelayMilliseconds > 0)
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
            if (loadSettings.EnableLoadThrottling)
            {
                _concurrencySemaphore.Release();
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
    public IEnumerator<T> GetEnumerator() => _dict.Keys.GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}
