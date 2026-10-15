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
}
