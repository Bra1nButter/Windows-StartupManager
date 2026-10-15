using WindowsStartupManager.Core.Engine;
using WindowsStartupManager.Core.Models;
using WindowsStartupManager.Core.Services;

namespace WindowsStartupManager.Core.Tests;

public class MockProcessRunner : IProcessRunner
{
    public List<string> ExecutedCommands { get; } = [];
    public int ReturnExitCode { get; set; } = 0;
    public int DelayMs { get; set; } = 0;

    public async Task<ProcessRunResult> RunProcessAsync(
        string executable, 
        string arguments, 
        string? workingDirectory = null, 
        bool runAsAdmin = false, 
        ProcessWindowMode windowMode = ProcessWindowMode.Normal, 
        bool waitForExit = true, 
        int timeoutSeconds = 60, 
        CancellationToken cancellationToken = default)
    {
        ExecutedCommands.Add($"{executable} {arguments}".Trim());
        if (DelayMs > 0)
        {
            await Task.Delay(DelayMs, cancellationToken);
        }
        return new ProcessRunResult(ReturnExitCode, "OK", string.Empty, DelayMs);
    }
}

public class MockNotificationService : INotificationService
{
    public List<(string Title, string Message, NotificationSeverity Severity)> Notifications { get; } = [];
    public event EventHandler<ExecutionLogEntry>? NotificationSent;

    public Task<bool> SendNotificationAsync(
        string title, 
        string message, 
        NotificationSeverity severity = NotificationSeverity.Info, 
        bool silent = false, 
        CancellationToken cancellationToken = default)
    {
        Notifications.Add((title, message, severity));
        NotificationSent?.Invoke(this, new ExecutionLogEntry { Message = $"Notification: {title}" });
        return Task.FromResult(true);
    }
}

public class MockSystemLoadMonitor : ISystemLoadMonitor
{
    public double SimulatedCpu { get; set; } = 15.0;
    public long SimulatedRamMb { get; set; } = 4096;

    public SystemLoadSnapshot GetCurrentSnapshot()
    {
        return new SystemLoadSnapshot(SimulatedCpu, SimulatedRamMb, 16384);
    }

    public Task<SystemLoadSnapshot> GetCurrentSnapshotAsync(CancellationToken cancellationToken = default)
    {
        return Task.FromResult(GetCurrentSnapshot());
    }
}

public class EngineTests
{
    [Fact]
    public async Task SimpleSequentialExecution_RunsAllNodesInOrder()
    {
        var proc = new MockProcessRunner();
        var notify = new MockNotificationService();
        var load = new MockSystemLoadMonitor();
        var engine = new StartupExecutionEngine(proc, notify, load);

        var profile = new StartupProfile { Name = "Test Profile" };
        var n1 = new StartupNode { Id = "n1", Title = "First", Type = StartupNodeType.Delay, DelayMilliseconds = 10 };
        var n2 = new StartupNode { Id = "n2", Title = "Second", Type = StartupNodeType.Notification, NotificationTitle = "Hello" };
        var n3 = new StartupNode { Id = "n3", Title = "Third", Type = StartupNodeType.Process, ExecutablePath = "test.exe" };

        profile.Nodes.AddRange([n1, n2, n3]);
        profile.Connections.Add(new NodeConnection(n1.Id, n2.Id));
        profile.Connections.Add(new NodeConnection(n2.Id, n3.Id));

        await engine.ExecuteProfileAsync(profile);

        Assert.Equal(NodeExecutionState.Succeeded, n1.ExecutionState);
        Assert.Equal(NodeExecutionState.Succeeded, n2.ExecutionState);
        Assert.Equal(NodeExecutionState.Succeeded, n3.ExecutionState);
        Assert.Single(notify.Notifications);
        Assert.Equal("Hello", notify.Notifications[0].Title);
        Assert.Single(proc.ExecutedCommands);
        Assert.Equal("test.exe", proc.ExecutedCommands[0]);
    }

    [Fact]
    public async Task MultiInput_WaitAll_WaitsForBothPredecessors()
    {
        var proc = new MockProcessRunner();
        var notify = new MockNotificationService();
        var load = new MockSystemLoadMonitor();
        var engine = new StartupExecutionEngine(proc, notify, load);

        var profile = new StartupProfile { Name = "MultiInput AND Test" };

        var branchA = new StartupNode { Id = "branchA", Title = "Branch A", Type = StartupNodeType.Delay, DelayMilliseconds = 50 };
        var branchB = new StartupNode { Id = "branchB", Title = "Branch B", Type = StartupNodeType.Delay, DelayMilliseconds = 20 };
        var joinNode = new StartupNode 
        { 
            Id = "join", 
            Title = "Join Node", 
            Type = StartupNodeType.Process, 
            ExecutablePath = "joined.exe",
            MultiInputMode = MultiInputMode.WaitAll 
        };

        profile.Nodes.AddRange([branchA, branchB, joinNode]);
        profile.Connections.Add(new NodeConnection(branchA.Id, joinNode.Id));
        profile.Connections.Add(new NodeConnection(branchB.Id, joinNode.Id));

        await engine.ExecuteProfileAsync(profile);

        Assert.Equal(NodeExecutionState.Succeeded, branchA.ExecutionState);
        Assert.Equal(NodeExecutionState.Succeeded, branchB.ExecutionState);
        Assert.Equal(NodeExecutionState.Succeeded, joinNode.ExecutionState);
        Assert.Single(proc.ExecutedCommands);
        Assert.Equal("joined.exe", proc.ExecutedCommands[0]);
    }

    [Fact]
    public async Task MultiInput_WaitAny_TriggersImmediatelyOnFirstSignal()
    {
        var proc = new MockProcessRunner();
        var notify = new MockNotificationService();
        var load = new MockSystemLoadMonitor();
        var engine = new StartupExecutionEngine(proc, notify, load);

        var profile = new StartupProfile { Name = "MultiInput OR Test" };

        var fastBranch = new StartupNode { Id = "fast", Title = "Fast", Type = StartupNodeType.Delay, DelayMilliseconds = 10 };
        var slowBranch = new StartupNode { Id = "slow", Title = "Slow", Type = StartupNodeType.Delay, DelayMilliseconds = 200 };
        var joinNode = new StartupNode 
        { 
            Id = "join", 
            Title = "Join Node", 
            Type = StartupNodeType.Process, 
            ExecutablePath = "fast_joined.exe",
            MultiInputMode = MultiInputMode.WaitAny 
        };

        profile.Nodes.AddRange([fastBranch, slowBranch, joinNode]);
        profile.Connections.Add(new NodeConnection(fastBranch.Id, joinNode.Id));
        profile.Connections.Add(new NodeConnection(slowBranch.Id, joinNode.Id));

        await engine.ExecuteProfileAsync(profile);

        Assert.Equal(NodeExecutionState.Succeeded, joinNode.ExecutionState);
        // Ensure join was executed exactly once even though two signals arrived
        Assert.Single(proc.ExecutedCommands);
        Assert.Equal("fast_joined.exe", proc.ExecutedCommands[0]);
    }

    [Fact]
    public async Task ConditionNode_BranchesCorrectly_AndSkipsOtherBranch()
    {
        var proc = new MockProcessRunner();
        var notify = new MockNotificationService();
        var load = new MockSystemLoadMonitor();
        var engine = new StartupExecutionEngine(proc, notify, load);

        var profile = new StartupProfile { Name = "Condition Test" };

        // Condition: check if day of week matches today
        var condNode = new StartupNode
        {
            Id = "cond",
            Title = "Condition",
            Type = StartupNodeType.Condition,
            ConditionType = ConditionType.DayOfWeek,
            ConditionValue = DateTime.Now.DayOfWeek.ToString() // always True
        };

        var trueAction = new StartupNode { Id = "trueNode", Title = "True Action", Type = StartupNodeType.Process, ExecutablePath = "true.exe" };
        var falseAction = new StartupNode { Id = "falseNode", Title = "False Action", Type = StartupNodeType.Process, ExecutablePath = "false.exe" };

        profile.Nodes.AddRange([condNode, trueAction, falseAction]);
        profile.Connections.Add(new NodeConnection(condNode.Id, trueAction.Id, "True", "Input"));
        profile.Connections.Add(new NodeConnection(condNode.Id, falseAction.Id, "False", "Input"));

        await engine.ExecuteProfileAsync(profile);

        Assert.Equal(NodeExecutionState.Succeeded, condNode.ExecutionState);
        Assert.Equal(NodeExecutionState.Succeeded, trueAction.ExecutionState);
        Assert.Equal(NodeExecutionState.Skipped, falseAction.ExecutionState);
        Assert.Single(proc.ExecutedCommands);
        Assert.Equal("true.exe", proc.ExecutedCommands[0]);
    }

    [Fact]
    public async Task LoopNode_ExecutesSpecifiedIterations()
    {
        var proc = new MockProcessRunner();
        var notify = new MockNotificationService();
        var load = new MockSystemLoadMonitor();
        var engine = new StartupExecutionEngine(proc, notify, load);

        var profile = new StartupProfile { Name = "Loop Test" };

        var loopNode = new StartupNode
        {
            Id = "loop",
            Title = "Loop 3 Times",
            Type = StartupNodeType.Loop,
            LoopType = LoopType.ForCount,
            LoopMaxIterations = 3,
            LoopDelayMs = 10
        };

        var afterLoop = new StartupNode
        {
            Id = "after",
            Title = "After Loop",
            Type = StartupNodeType.Process,
            ExecutablePath = "after_loop.exe"
        };

        profile.Nodes.AddRange([loopNode, afterLoop]);
        profile.Connections.Add(new NodeConnection(loopNode.Id, afterLoop.Id, "Completed", "Input"));

        await engine.ExecuteProfileAsync(profile);

        Assert.Equal(NodeExecutionState.Succeeded, loopNode.ExecutionState);
        Assert.Equal(3, loopNode.CurrentIteration);
        Assert.Equal(NodeExecutionState.Succeeded, afterLoop.ExecutionState);
        Assert.Single(proc.ExecutedCommands);
    }

    [Fact]
    public async Task DisabledGroup_SkipsAllChildren()
    {
        var proc = new MockProcessRunner();
        var notify = new MockNotificationService();
        var load = new MockSystemLoadMonitor();
        var engine = new StartupExecutionEngine(proc, notify, load);

        var profile = new StartupProfile { Name = "Group Test" };

        var group = new NodeGroup
        {
            Id = "grp1",
            Title = "Disabled Group",
            IsEnabled = false
        };

        var child1 = new StartupNode { Id = "c1", Title = "Child 1", Type = StartupNodeType.Process, ExecutablePath = "c1.exe", GroupId = group.Id };
        var normalNode = new StartupNode { Id = "norm", Title = "Normal", Type = StartupNodeType.Process, ExecutablePath = "norm.exe" };

        profile.Groups.Add(group);
        profile.Nodes.AddRange([child1, normalNode]);

        await engine.ExecuteProfileAsync(profile);

        Assert.Equal(NodeExecutionState.Skipped, child1.ExecutionState);
        Assert.Equal(NodeExecutionState.Succeeded, normalNode.ExecutionState);
        Assert.Single(proc.ExecutedCommands);
        Assert.Equal("norm.exe", proc.ExecutedCommands[0]);
    }

    [Fact]
    public async Task LoadGuard_PassesWhenSystemLoadSafe()
    {
        var proc = new MockProcessRunner();
        var notify = new MockNotificationService();
        var load = new MockSystemLoadMonitor { SimulatedCpu = 25.0, SimulatedRamMb = 8192 };
        var engine = new StartupExecutionEngine(proc, notify, load);

        var profile = new StartupProfile { Name = "Load Guard Test" };
        var guard = new StartupNode
        {
            Id = "guard",
            Title = "Load Guard",
            Type = StartupNodeType.LoadGuard,
            MaxCpuPercent = 50.0,
            MinRamMb = 1024,
            CooldownWaitSeconds = 2
        };

        profile.Nodes.Add(guard);

        await engine.ExecuteProfileAsync(profile);

        Assert.Equal(NodeExecutionState.Succeeded, guard.ExecutionState);
    }

    [Fact]
    public async Task JsonProfileRepository_RoundTripSerialization_PreservesAllData()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"startup_prof_{Guid.NewGuid():N}.json");
        try
        {
            var repo = new JsonProfileRepository(tempFile);
            var sample = repo.CreateDefaultSampleProfile();

            await repo.SaveProfilesAsync([sample]);

            var loaded = await repo.LoadProfilesAsync();
            Assert.Single(loaded);
            var first = loaded[0];

            Assert.Equal(sample.Id, first.Id);
            Assert.Equal(sample.Name, first.Name);
            Assert.Equal(sample.Nodes.Count, first.Nodes.Count);
            Assert.Equal(sample.Connections.Count, first.Connections.Count);
            Assert.Equal(sample.Groups.Count, first.Groups.Count);
            Assert.Equal(MultiInputMode.WaitAll, first.Nodes.First(n => n.Id == "node_converged_app").MultiInputMode);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task EmptyProfile_ExecutesWithoutError()
    {
        var proc = new MockProcessRunner();
        var notify = new MockNotificationService();
        var load = new MockSystemLoadMonitor();
        var engine = new StartupExecutionEngine(proc, notify, load);

        var profile = new StartupProfile { Name = "Empty Profile" };
        await engine.ExecuteProfileAsync(profile);

        Assert.False(engine.IsRunning);
    }

    [Fact]
    public async Task DisconnectedNodes_AllExecuteAsRoots()
    {
        var proc = new MockProcessRunner();
        var notify = new MockNotificationService();
        var load = new MockSystemLoadMonitor();
        var engine = new StartupExecutionEngine(proc, notify, load);

        var profile = new StartupProfile { Name = "Disconnected Profile" };
        var n1 = new StartupNode { Id = "d1", Title = "Disc 1", Type = StartupNodeType.Delay, DelayMilliseconds = 10 };
        var n2 = new StartupNode { Id = "d2", Title = "Disc 2", Type = StartupNodeType.Delay, DelayMilliseconds = 10 };
        var n3 = new StartupNode { Id = "d3", Title = "Disc 3", Type = StartupNodeType.Delay, DelayMilliseconds = 10 };

        profile.Nodes.AddRange([n1, n2, n3]);
        // No connections

        await engine.ExecuteProfileAsync(profile);

        Assert.Equal(NodeExecutionState.Succeeded, n1.ExecutionState);
        Assert.Equal(NodeExecutionState.Succeeded, n2.ExecutionState);
        Assert.Equal(NodeExecutionState.Succeeded, n3.ExecutionState);
    }

    [Fact]
    public async Task MultiInput_ThreeBranchesWaitAll_OnlyRunsAfterAllThree()
    {
        var proc = new MockProcessRunner();
        var notify = new MockNotificationService();
        var load = new MockSystemLoadMonitor();
        var engine = new StartupExecutionEngine(proc, notify, load);

        var profile = new StartupProfile { Name = "Triple AND Test" };

        var b1 = new StartupNode { Id = "b1", Title = "B1", Type = StartupNodeType.Delay, DelayMilliseconds = 10 };
        var b2 = new StartupNode { Id = "b2", Title = "B2", Type = StartupNodeType.Delay, DelayMilliseconds = 30 };
        var b3 = new StartupNode { Id = "b3", Title = "B3", Type = StartupNodeType.Delay, DelayMilliseconds = 50 };

        var join = new StartupNode 
        { 
            Id = "tripleJoin", 
            Title = "Triple Join", 
            Type = StartupNodeType.Process, 
            ExecutablePath = "triple.exe",
            MultiInputMode = MultiInputMode.WaitAll 
        };

        profile.Nodes.AddRange([b1, b2, b3, join]);
        profile.Connections.Add(new NodeConnection(b1.Id, join.Id));
        profile.Connections.Add(new NodeConnection(b2.Id, join.Id));
        profile.Connections.Add(new NodeConnection(b3.Id, join.Id));

        await engine.ExecuteProfileAsync(profile);

        Assert.Equal(NodeExecutionState.Succeeded, b1.ExecutionState);
        Assert.Equal(NodeExecutionState.Succeeded, b2.ExecutionState);
        Assert.Equal(NodeExecutionState.Succeeded, b3.ExecutionState);
        Assert.Equal(NodeExecutionState.Succeeded, join.ExecutionState);
        Assert.Single(proc.ExecutedCommands);
        Assert.Equal("triple.exe", proc.ExecutedCommands[0]);
    }

    [Fact]
    public async Task FailGraphOnError_False_ContinuesOtherNodes()
    {
        var proc = new MockProcessRunner { ReturnExitCode = 1 }; // error code
        var notify = new MockNotificationService();
        var load = new MockSystemLoadMonitor();
        var engine = new StartupExecutionEngine(proc, notify, load);

        var profile = new StartupProfile { Name = "Soft Error Test" };

        var failingNode = new StartupNode 
        { 
            Id = "fail", 
            Title = "Failing", 
            Type = StartupNodeType.Process, 
            ExecutablePath = "bad.exe",
            WaitForExit = true,
            ExpectedExitCode = 0,
            FailGraphOnError = false 
        };

        var otherNode = new StartupNode 
        { 
            Id = "other", 
            Title = "Other", 
            Type = StartupNodeType.Delay, 
            DelayMilliseconds = 10 
        };

        profile.Nodes.AddRange([failingNode, otherNode]);

        await engine.ExecuteProfileAsync(profile);

        Assert.Equal(NodeExecutionState.Failed, failingNode.ExecutionState);
        Assert.Equal(NodeExecutionState.Succeeded, otherNode.ExecutionState);
    }

    [Fact]
    public async Task InvertCondition_InvertsBranchEvaluation()
    {
        var proc = new MockProcessRunner();
        var notify = new MockNotificationService();
        var load = new MockSystemLoadMonitor();
        var engine = new StartupExecutionEngine(proc, notify, load);

        var profile = new StartupProfile { Name = "Inverted Condition Test" };

        var cond = new StartupNode
        {
            Id = "c1",
            Title = "Check Path Not Exists",
            Type = StartupNodeType.Condition,
            ConditionType = ConditionType.PathExists,
            ConditionTarget = "C:\\definitely_non_existent_folder_xyz_12345",
            InvertCondition = true // false inverted -> true
        };

        var onTrue = new StartupNode { Id = "onTrue", Title = "OnTrue", Type = StartupNodeType.Process, ExecutablePath = "true.exe" };
        var onFalse = new StartupNode { Id = "onFalse", Title = "OnFalse", Type = StartupNodeType.Process, ExecutablePath = "false.exe" };

        profile.Nodes.AddRange([cond, onTrue, onFalse]);
        profile.Connections.Add(new NodeConnection(cond.Id, onTrue.Id, "True", "Input"));
        profile.Connections.Add(new NodeConnection(cond.Id, onFalse.Id, "False", "Input"));

        await engine.ExecuteProfileAsync(profile);

        Assert.Equal(NodeExecutionState.Succeeded, cond.ExecutionState);
        Assert.Equal(NodeExecutionState.Succeeded, onTrue.ExecutionState);
        Assert.Equal(NodeExecutionState.Skipped, onFalse.ExecutionState);
    }

    [Fact]
    public async Task LoadGuard_WhenHeavy_TimesOutAndProceedsGracefully()
    {
        var proc = new MockProcessRunner();
        var notify = new MockNotificationService();
        // High CPU simulated
        var load = new MockSystemLoadMonitor { SimulatedCpu = 99.0, SimulatedRamMb = 8192 };
        var engine = new StartupExecutionEngine(proc, notify, load);

        var profile = new StartupProfile { Name = "Guard Cooldown Timeout Test" };
        var guard = new StartupNode
        {
            Id = "guard",
            Title = "Load Guard",
            Type = StartupNodeType.LoadGuard,
            MaxCpuPercent = 50.0,
            MinRamMb = 1024,
            CooldownWaitSeconds = 1 // 1 sec timeout
        };

        profile.Nodes.Add(guard);

        await engine.ExecuteProfileAsync(profile);

        // Guard should gracefully complete with success after timeout rather than aborting startup
        Assert.Equal(NodeExecutionState.Succeeded, guard.ExecutionState);
    }

    [Fact]
    public void StartupRegistryService_GetExistingStartupItems_DoesNotThrow()
    {
        var registryService = new WindowsStartupRegistryService();
        var items = registryService.GetExistingStartupItems();
        Assert.NotNull(items);
        // Under Windows, there is almost always at least 0 or more items in HKCU/HKLM/Startup
    }

    [Fact]
    public async Task DefaultSampleProfile_FullExecution_RunsAllNodesToSuccess()
    {
        var proc = new MockProcessRunner();
        var notify = new MockNotificationService();
        var load = new MockSystemLoadMonitor { SimulatedCpu = 10.0, SimulatedRamMb = 8192 };
        var engine = new StartupExecutionEngine(proc, notify, load);

        var repo = new JsonProfileRepository();
        var profile = repo.CreateDefaultSampleProfile();

        // Ensure loop iterations and delay are quick for test
        var loopNode = profile.Nodes.FirstOrDefault(n => n.Id == "node_loop_health");
        Assert.NotNull(loopNode);
        loopNode.LoopMaxIterations = 2;
        loopNode.LoopDelayMs = 1;

        var delayNodes = profile.Nodes.Where(n => n.Type == StartupNodeType.Delay).ToList();
        foreach (var d in delayNodes)
        {
            d.DelayMilliseconds = 5;
        }

        foreach (var g in profile.Groups)
        {
            g.GroupDelayMs = 5;
        }

        await engine.ExecuteProfileAsync(profile);

        // In the default sample profile, cmd.exe exists, so Condition "Проверка сети" takes the "True" branch.
        // Therefore, node_notify_offline ("Автономный режим") is properly skipped.
        var offlineNode = profile.Nodes.First(n => n.Id == "node_notify_offline");
        Assert.Equal(NodeExecutionState.Skipped, offlineNode.ExecutionState);

        // All active path nodes must succeed (none skipped or failed)
        var activeNodes = profile.Nodes.Where(n => n.Id != "node_notify_offline").ToList();
        foreach (var node in activeNodes)
        {
            Assert.True(node.ExecutionState == NodeExecutionState.Succeeded, 
                $"Node '{node.Title}' ({node.Id}, {node.Type}) expected Succeeded but was {node.ExecutionState}. Error: {node.LastError}");
        }

        var convergedNode = profile.Nodes.First(n => n.Id == "node_converged_app");
        Assert.Equal(NodeExecutionState.Succeeded, convergedNode.ExecutionState);

        var finalNotifyNode = profile.Nodes.First(n => n.Id == "node_final_notify");
        Assert.Equal(NodeExecutionState.Succeeded, finalNotifyNode.ExecutionState);
    }

    [Fact]
    public async Task LoopNode_WithLoopBody_ExecutesEachIteration()
    {
        var proc = new MockProcessRunner();
        var notify = new MockNotificationService();
        var load = new MockSystemLoadMonitor();
        var engine = new StartupExecutionEngine(proc, notify, load);

        var profile = new StartupProfile { Name = "Loop Body Test" };

        var loopNode = new StartupNode
        {
            Id = "loop_master",
            Title = "Master Loop",
            Type = StartupNodeType.Loop,
            LoopType = LoopType.ForCount,
            LoopMaxIterations = 3,
            LoopDelayMs = 5
        };

        var bodyAction = new StartupNode
        {
            Id = "loop_body_action",
            Title = "Body Action",
            Type = StartupNodeType.Process,
            ExecutablePath = "ping_service.exe"
        };

        var completedAction = new StartupNode
        {
            Id = "after_loop_action",
            Title = "Done Action",
            Type = StartupNodeType.Process,
            ExecutablePath = "summary.exe"
        };

        profile.Nodes.AddRange([loopNode, bodyAction, completedAction]);
        profile.Connections.Add(new NodeConnection(loopNode.Id, bodyAction.Id, "LoopBody", "Input"));
        profile.Connections.Add(new NodeConnection(loopNode.Id, completedAction.Id, "Completed", "Input"));

        await engine.ExecuteProfileAsync(profile);

        Assert.Equal(NodeExecutionState.Succeeded, loopNode.ExecutionState);
        Assert.Equal(NodeExecutionState.Succeeded, bodyAction.ExecutionState);
        Assert.Equal(NodeExecutionState.Succeeded, completedAction.ExecutionState);

        // Body action must have been executed 3 times (once per iteration)
        int bodyRunCount = proc.ExecutedCommands.Count(c => c == "ping_service.exe");
        Assert.Equal(3, bodyRunCount);

        // Completed action must have been executed exactly once
        int completedRunCount = proc.ExecutedCommands.Count(c => c == "summary.exe");
        Assert.Equal(1, completedRunCount);
    }

    private class StepCountingProcessRunner : IProcessRunner
    {
        private int _callCount = 0;
        public int CallCount => _callCount;
        public int FailUntilAttempt { get; set; } = 2;

        public Task<ProcessRunResult> RunProcessAsync(
            string executable, 
            string arguments, 
            string? workingDirectory = null, 
            bool runAsAdmin = false, 
            ProcessWindowMode windowMode = ProcessWindowMode.Normal, 
            bool waitForExit = true, 
            int timeoutSeconds = 60, 
            CancellationToken cancellationToken = default)
        {
            int current = Interlocked.Increment(ref _callCount);
            if (current < FailUntilAttempt)
            {
                return Task.FromResult(new ProcessRunResult(1, string.Empty, "Simulated Error", 0));
            }
            return Task.FromResult(new ProcessRunResult(0, "Success", string.Empty, 0));
        }
    }

    [Fact]
    public async Task LoopNode_RetryUntilSuccess_StopsOnSuccess()
    {
        var proc = new StepCountingProcessRunner { FailUntilAttempt = 2 };
        var notify = new MockNotificationService();
        var load = new MockSystemLoadMonitor();
        var engine = new StartupExecutionEngine(proc, notify, load);

        var profile = new StartupProfile { Name = "Loop Retry Test" };

        var loopNode = new StartupNode
        {
            Id = "loop_retry",
            Title = "Retry Loop",
            Type = StartupNodeType.Loop,
            LoopType = LoopType.RetryUntilSuccess,
            LoopMaxIterations = 5,
            LoopDelayMs = 5,
            LoopBreakOnSuccess = true
        };

        var bodyAction = new StartupNode
        {
            Id = "retry_body",
            Title = "Retry Target",
            Type = StartupNodeType.Process,
            ExecutablePath = "connect_db.exe",
            WaitForExit = true
        };

        profile.Nodes.AddRange([loopNode, bodyAction]);
        profile.Connections.Add(new NodeConnection(loopNode.Id, bodyAction.Id, "LoopBody", "Input"));

        await engine.ExecuteProfileAsync(profile);

        Assert.Equal(NodeExecutionState.Succeeded, loopNode.ExecutionState);
        Assert.Equal(NodeExecutionState.Succeeded, bodyAction.ExecutionState);

        // Body must have run exactly 2 times and stopped early before iteration 5
        Assert.Equal(2, proc.CallCount);
        Assert.Equal(2, loopNode.CurrentIteration);
    }

    [Theory]
    [InlineData(GateType.And, true, true, true)]
    [InlineData(GateType.And, true, false, false)]
    [InlineData(GateType.Or, true, false, true)]
    [InlineData(GateType.Or, false, false, false)]
    [InlineData(GateType.Xor, true, false, true)]
    [InlineData(GateType.Xor, true, true, false)]
    [InlineData(GateType.Not, true, false, false)]
    [InlineData(GateType.Not, false, false, true)]
    public async Task GateNode_LogicEvaluation_CorrectBranchTaken(GateType gateType, bool inAVal, bool inBVal, bool expectTrueOutput)
    {
        var proc = new MockProcessRunner();
        var notify = new MockNotificationService();
        var load = new MockSystemLoadMonitor();
        var engine = new StartupExecutionEngine(proc, notify, load);

        var profile = new StartupProfile { Name = "Gate Logic Test" };

        var inA = new StartupNode
        {
            Id = "inA",
            Title = "Input A",
            Type = StartupNodeType.Condition,
            ConditionType = ConditionType.DayOfWeek,
            ConditionValue = DateTime.Now.DayOfWeek.ToString(),
            InvertCondition = !inAVal
        };

        var gate = new StartupNode
        {
            Id = "gate",
            Title = "Logic Gate",
            Type = StartupNodeType.Gate,
            GateType = gateType,
            MultiInputMode = MultiInputMode.WaitAll
        };

        var trueTarget = new StartupNode { Id = "onOutput", Title = "Output Target", Type = StartupNodeType.Process, ExecutablePath = "true_out.exe" };
        var falseTarget = new StartupNode { Id = "onFailure", Title = "Failure Target", Type = StartupNodeType.Process, ExecutablePath = "false_out.exe" };

        profile.Nodes.AddRange([inA, gate, trueTarget, falseTarget]);
        profile.Connections.Add(new NodeConnection(inA.Id, gate.Id, "True", "Input"));
        profile.Connections.Add(new NodeConnection(gate.Id, trueTarget.Id, "Output", "Input"));
        profile.Connections.Add(new NodeConnection(gate.Id, falseTarget.Id, "Failure", "Input"));

        if (gateType != GateType.Not)
        {
            var inB = new StartupNode
            {
                Id = "inB",
                Title = "Input B",
                Type = StartupNodeType.Condition,
                ConditionType = ConditionType.DayOfWeek,
                ConditionValue = DateTime.Now.DayOfWeek.ToString(),
                InvertCondition = !inBVal
            };
            profile.Nodes.Add(inB);
            profile.Connections.Add(new NodeConnection(inB.Id, gate.Id, "True", "Input"));
        }

        await engine.ExecuteProfileAsync(profile);

        Assert.Equal(NodeExecutionState.Succeeded, gate.ExecutionState);
        if (expectTrueOutput)
        {
            Assert.Equal(NodeExecutionState.Succeeded, trueTarget.ExecutionState);
            Assert.Equal(NodeExecutionState.Skipped, falseTarget.ExecutionState);
        }
        else
        {
            Assert.Equal(NodeExecutionState.Skipped, trueTarget.ExecutionState);
            Assert.Equal(NodeExecutionState.Succeeded, falseTarget.ExecutionState);
        }
    }

    [Fact]
    public async Task GroupExecution_Sequential_ExecutesInOrder()
    {
        var proc = new MockProcessRunner();
        var notify = new MockNotificationService();
        var load = new MockSystemLoadMonitor();
        var engine = new StartupExecutionEngine(proc, notify, load);

        var profile = new StartupProfile { Name = "Sequential Group Test" };
        var group = new NodeGroup
        {
            Id = "grp_seq",
            Title = "Sequential Group",
            ExecutionMode = GroupExecutionMode.Sequential,
            GroupDelayMs = 5
        };

        var n1 = new StartupNode { Id = "n1", GroupId = group.Id, OrderIndex = 0, Title = "Node 1", Type = StartupNodeType.Process, ExecutablePath = "step1.exe" };
        var n2 = new StartupNode { Id = "n2", GroupId = group.Id, OrderIndex = 1, Title = "Node 2", Type = StartupNodeType.Process, ExecutablePath = "step2.exe" };
        var n3 = new StartupNode { Id = "n3", GroupId = group.Id, OrderIndex = 2, Title = "Node 3", Type = StartupNodeType.Process, ExecutablePath = "step3.exe" };

        profile.Groups.Add(group);
        profile.Nodes.AddRange([n3, n1, n2]); // Unordered in list to verify OrderIndex sorting

        await engine.ExecuteProfileAsync(profile);

        Assert.Equal(NodeExecutionState.Succeeded, n1.ExecutionState);
        Assert.Equal(NodeExecutionState.Succeeded, n2.ExecutionState);
        Assert.Equal(NodeExecutionState.Succeeded, n3.ExecutionState);

        Assert.Equal(3, proc.ExecutedCommands.Count);
        Assert.Equal("step1.exe", proc.ExecutedCommands[0]);
        Assert.Equal("step2.exe", proc.ExecutedCommands[1]);
        Assert.Equal("step3.exe", proc.ExecutedCommands[2]);
    }

    [Fact]
    public void NotificationService_EncodesScriptCorrectly()
    {
        string rawTitle = "Danger <&> Test";
        string rawMessage = "PowerShell 'Quotes' & <Tags>";
        string xmlTitle = System.Security.SecurityElement.Escape(rawTitle)!;
        string xmlMsg = System.Security.SecurityElement.Escape(rawMessage)!;

        string script = WindowsActionCenterNotificationService.BuildPowerShellScript(xmlTitle, xmlMsg, silent: true);

        Assert.Contains("Danger &lt;&amp;&gt; Test", script);
        Assert.Contains("PowerShell &apos;Quotes&apos; &amp; &lt;Tags&gt;", script);
        Assert.Contains("<audio silent=\"true\" />", script);

        // Verify Base64 UTF-16LE round trip
        byte[] bytes = System.Text.Encoding.Unicode.GetBytes(script);
        string base64 = Convert.ToBase64String(bytes);

        byte[] decodedBytes = Convert.FromBase64String(base64);
        string decodedScript = System.Text.Encoding.Unicode.GetString(decodedBytes);

        Assert.Equal(script, decodedScript);
    }
}
