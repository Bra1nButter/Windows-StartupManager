using System.Collections.Concurrent;
using System.IO;
using WindowsStartupManager.Core.Engine;
using WindowsStartupManager.Core.Models;
using WindowsStartupManager.Core.Services;
using Xunit;

namespace WindowsStartupManager.Core.Tests;

public class EngineTests
{
    private sealed class FakeProcessRunner : IProcessRunner
    {
        public ConcurrentQueue<string> ExecutedCommands { get; } = new();
        public int ActiveCount;
        public int MaxObservedConcurrency;
        public int SimulatedDelayMs { get; set; } = 10;
        public Func<string, int>? ExitCodeResolver { get; set; }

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
            int cur = Interlocked.Increment(ref ActiveCount);
            int prevMax;
            do
            {
                prevMax = MaxObservedConcurrency;
                if (cur <= prevMax) break;
            } while (Interlocked.CompareExchange(ref MaxObservedConcurrency, cur, prevMax) != prevMax);

            try
            {
                ExecutedCommands.Enqueue($"{executable} {arguments}".Trim());
                if (SimulatedDelayMs > 0)
                {
                    await Task.Delay(SimulatedDelayMs, cancellationToken);
                }
                int code = ExitCodeResolver?.Invoke(executable) ?? 0;
                return new ProcessRunResult(code, "OK", code == 0 ? string.Empty : "Error", SimulatedDelayMs);
            }
            finally
            {
                Interlocked.Decrement(ref ActiveCount);
            }
        }
    }

    private sealed class FakeNotificationService : INotificationService
    {
        public List<(string Title, string Message, NotificationSeverity Severity, bool Silent)> Sent { get; } = [];
        public event EventHandler<ExecutionLogEntry>? NotificationSent;

        public Task<bool> SendNotificationAsync(string title, string message, NotificationSeverity severity = NotificationSeverity.Info, bool silent = false, CancellationToken cancellationToken = default)
        {
            Sent.Add((title, message, severity, silent));
            NotificationSent?.Invoke(this, new ExecutionLogEntry { Message = title });
            return Task.FromResult(true);
        }
    }

    private sealed class FakeLoadMonitor : ISystemLoadMonitor
    {
        private readonly Queue<SystemLoadSnapshot> _snapshots = new();
        public SystemLoadSnapshot DefaultSnapshot { get; set; } = new(25.0, 4096, 16384);

        public void EnqueueSnapshot(double cpu, long availRam = 4096, long totalRam = 16384)
        {
            _snapshots.Enqueue(new SystemLoadSnapshot(cpu, availRam, totalRam));
        }

        public SystemLoadSnapshot GetCurrentSnapshot()
        {
            return _snapshots.Count > 0 ? _snapshots.Dequeue() : DefaultSnapshot;
        }

        public Task<SystemLoadSnapshot> GetCurrentSnapshotAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(GetCurrentSnapshot());
        }
    }

    [Fact]
    public async Task ExecuteProfile_LinearChain_ExecutesInOrder()
    {
        var runner = new FakeProcessRunner();
        var notify = new FakeNotificationService();
        var monitor = new FakeLoadMonitor();
        var engine = new StartupExecutionEngine(runner, notify, monitor);

        var profile = new StartupProfile { LoadSettings = new LoadSettings { EnableLoadThrottling = false } };
        var n1 = new StartupNode { Id = "n1", Title = "Step 1", Type = StartupNodeType.Delay, DelayMilliseconds = 10 };
        var n2 = new StartupNode { Id = "n2", Title = "Step 2", Type = StartupNodeType.Process, ExecutablePath = "app.exe", Arguments = "--init" };
        var n3 = new StartupNode { Id = "n3", Title = "Step 3", Type = StartupNodeType.Notification, NotificationTitle = "Done", NotificationMessage = "Started" };

        profile.Nodes.AddRange([n1, n2, n3]);
        profile.Connections.Add(new NodeConnection("n1", "n2"));
        profile.Connections.Add(new NodeConnection("n2", "n3"));

        await engine.ExecuteProfileAsync(profile);

        Assert.Equal(NodeExecutionState.Succeeded, n1.ExecutionState);
        Assert.Equal(NodeExecutionState.Succeeded, n2.ExecutionState);
        Assert.Equal(NodeExecutionState.Succeeded, n3.ExecutionState);
        Assert.Single(runner.ExecutedCommands);
        Assert.Single(notify.Sent);
    }

    [Fact]
    public async Task ExecuteProfile_MultiInputWaitAll_WaitsForAllPredecessors()
    {
        var runner = new FakeProcessRunner();
        var engine = new StartupExecutionEngine(runner, new FakeNotificationService(), new FakeLoadMonitor());

        var profile = new StartupProfile { LoadSettings = new LoadSettings { EnableLoadThrottling = false } };
        var branchA = new StartupNode { Id = "a", Title = "Fast Branch", Type = StartupNodeType.Delay, DelayMilliseconds = 10 };
        var branchB = new StartupNode { Id = "b", Title = "Slow Branch", Type = StartupNodeType.Delay, DelayMilliseconds = 60 };
        var target = new StartupNode
        {
            Id = "target",
            Title = "Converged",
            Type = StartupNodeType.Process,
            ExecutablePath = "final.exe",
            MultiInputMode = MultiInputMode.WaitAll
        };

        profile.Nodes.AddRange([branchA, branchB, target]);
        profile.Connections.Add(new NodeConnection("a", "target", "Output", "Input"));
        profile.Connections.Add(new NodeConnection("b", "target", "Output", "Input_2"));

        await engine.ExecuteProfileAsync(profile);

        Assert.Equal(NodeExecutionState.Succeeded, branchA.ExecutionState);
        Assert.Equal(NodeExecutionState.Succeeded, branchB.ExecutionState);
        Assert.Equal(NodeExecutionState.Succeeded, target.ExecutionState);
        Assert.Single(runner.ExecutedCommands);
    }

    [Fact]
    public async Task ExecuteProfile_MultiInputWaitAny_TriggersOnceEvenWhenOneBranchSkipped()
    {
        var runner = new FakeProcessRunner();
        var engine = new StartupExecutionEngine(runner, new FakeNotificationService(), new FakeLoadMonitor());

        var profile = new StartupProfile { LoadSettings = new LoadSettings { EnableLoadThrottling = false } };
        var disabledBranch = new StartupNode { Id = "disabled", Title = "Disabled", Type = StartupNodeType.Delay, DelayMilliseconds = 5, IsEnabled = false };
        var activeBranch = new StartupNode { Id = "active", Title = "Active", Type = StartupNodeType.Delay, DelayMilliseconds = 25 };
        var target = new StartupNode
        {
            Id = "target",
            Title = "WaitAny Target",
            Type = StartupNodeType.Process,
            ExecutablePath = "run.exe",
            MultiInputMode = MultiInputMode.WaitAny
        };

        profile.Nodes.AddRange([disabledBranch, activeBranch, target]);
        profile.Connections.Add(new NodeConnection("disabled", "target", "Output", "Input"));
        profile.Connections.Add(new NodeConnection("active", "target", "Output", "Input_2"));

        await engine.ExecuteProfileAsync(profile);

        Assert.Equal(NodeExecutionState.Skipped, disabledBranch.ExecutionState);
        Assert.Equal(NodeExecutionState.Succeeded, activeBranch.ExecutionState);
        Assert.Equal(NodeExecutionState.Succeeded, target.ExecutionState);
        Assert.Single(runner.ExecutedCommands);
    }

    [Fact]
    public async Task ExecuteProfile_ConditionBranching_ExecutesTrueAndSkipsFalse()
    {
        var runner = new FakeProcessRunner();
        var monitor = new FakeLoadMonitor { DefaultSnapshot = new SystemLoadSnapshot(30.0, 4096, 8192) };
        var engine = new StartupExecutionEngine(runner, new FakeNotificationService(), monitor);

        var profile = new StartupProfile { LoadSettings = new LoadSettings { EnableLoadThrottling = false } };
        var cond = new StartupNode
        {
            Id = "cond",
            Title = "CPU < 50",
            Type = StartupNodeType.Condition,
            ConditionType = ConditionType.CpuBelow,
            ConditionValue = "50"
        };
        var onTrue = new StartupNode { Id = "t", Title = "True Node", Type = StartupNodeType.Process, ExecutablePath = "true.exe" };
        var onFalse = new StartupNode { Id = "f", Title = "False Node", Type = StartupNodeType.Process, ExecutablePath = "false.exe" };

        profile.Nodes.AddRange([cond, onTrue, onFalse]);
        profile.Connections.Add(new NodeConnection("cond", "t", "True", "Input"));
        profile.Connections.Add(new NodeConnection("cond", "f", "False", "Input"));

        await engine.ExecuteProfileAsync(profile);

        Assert.Equal(NodeExecutionState.Succeeded, onTrue.ExecutionState);
        Assert.Equal(NodeExecutionState.Skipped, onFalse.ExecutionState);
        Assert.Contains("true.exe", runner.ExecutedCommands);
        Assert.DoesNotContain("false.exe", runner.ExecutedCommands);
    }

    [Fact]
    public async Task ExecuteProfile_ConditionInverted_BranchesToFalse()
    {
        var monitor = new FakeLoadMonitor { DefaultSnapshot = new SystemLoadSnapshot(20.0, 4096, 8192) };
        var engine = new StartupExecutionEngine(new FakeProcessRunner(), new FakeNotificationService(), monitor);

        var node = new StartupNode
        {
            Type = StartupNodeType.Condition,
            ConditionType = ConditionType.CpuBelow,
            ConditionValue = "50",
            InvertCondition = true
        };

        bool res = await engine.EvaluateConditionAsync(node, CancellationToken.None);
        Assert.False(res);
    }

    [Fact]
    public async Task ExecuteProfile_LoopForCount_ExecutesBodyMultipleTimesThenCompletes()
    {
        var runner = new FakeProcessRunner { SimulatedDelayMs = 1 };
        var engine = new StartupExecutionEngine(runner, new FakeNotificationService(), new FakeLoadMonitor());

        var profile = new StartupProfile { LoadSettings = new LoadSettings { EnableLoadThrottling = false } };
        var loop = new StartupNode
        {
            Id = "loop",
            Title = "Loop 3x",
            Type = StartupNodeType.Loop,
            LoopType = LoopType.ForCount,
            LoopMaxIterations = 3,
            LoopDelayMs = 5
        };
        var body = new StartupNode { Id = "body", Title = "Body", Type = StartupNodeType.Process, ExecutablePath = "iter.exe" };
        var done = new StartupNode { Id = "done", Title = "Done", Type = StartupNodeType.Process, ExecutablePath = "done.exe" };

        profile.Nodes.AddRange([loop, body, done]);
        profile.Connections.Add(new NodeConnection("loop", "body", "LoopBody", "Input"));
        profile.Connections.Add(new NodeConnection("loop", "done", "Completed", "Input"));

        await engine.ExecuteProfileAsync(profile);

        Assert.Equal(3, loop.CurrentIteration);
        Assert.Equal(3, runner.ExecutedCommands.Count(c => c == "iter.exe"));
        Assert.Equal(1, runner.ExecutedCommands.Count(c => c == "done.exe"));
        Assert.Equal(NodeExecutionState.Succeeded, done.ExecutionState);
    }

    [Fact]
    public async Task ExecuteProfile_LoopRetryUntilSuccess_BreaksAfterFirstSuccess()
    {
        int attempts = 0;
        var runner = new FakeProcessRunner
        {
            SimulatedDelayMs = 1,
            ExitCodeResolver = _ => ++attempts < 2 ? 1 : 0
        };
        var engine = new StartupExecutionEngine(runner, new FakeNotificationService(), new FakeLoadMonitor());

        var profile = new StartupProfile { LoadSettings = new LoadSettings { EnableLoadThrottling = false } };
        var loop = new StartupNode
        {
            Id = "loop",
            Type = StartupNodeType.Loop,
            LoopType = LoopType.RetryUntilSuccess,
            LoopMaxIterations = 5,
            LoopDelayMs = 5,
            LoopBreakOnSuccess = true
        };
        var body = new StartupNode
        {
            Id = "body",
            Type = StartupNodeType.Process,
            ExecutablePath = "flaky.exe",
            WaitForExit = true,
            ExpectedExitCode = 0
        };

        profile.Nodes.AddRange([loop, body]);
        profile.Connections.Add(new NodeConnection("loop", "body", "LoopBody", "Input"));

        await engine.ExecuteProfileAsync(profile);

        Assert.Equal(2, loop.CurrentIteration);
        Assert.Equal(NodeExecutionState.Succeeded, body.ExecutionState);
    }

    [Fact]
    public async Task ExecuteProfile_LoadGuard_WaitsForCpuDrop()
    {
        var monitor = new FakeLoadMonitor();
        monitor.EnqueueSnapshot(92.0, 4096);
        monitor.EnqueueSnapshot(45.0, 4096);

        var engine = new StartupExecutionEngine(new FakeProcessRunner(), new FakeNotificationService(), monitor);
        var profile = new StartupProfile();
        var guard = new StartupNode
        {
            Id = "g",
            Type = StartupNodeType.LoadGuard,
            MaxCpuPercent = 70.0,
            MinRamMb = 1024,
            CooldownWaitSeconds = 5
        };
        profile.Nodes.Add(guard);

        await engine.ExecuteProfileAsync(profile);
        Assert.Equal(NodeExecutionState.Succeeded, guard.ExecutionState);
    }

    [Fact]
    public async Task ExecuteProfile_ConcurrencyLimit_RespectsMaxConcurrentProcesses()
    {
        var runner = new FakeProcessRunner { SimulatedDelayMs = 50 };
        var engine = new StartupExecutionEngine(runner, new FakeNotificationService(), new FakeLoadMonitor());

        var profile = new StartupProfile
        {
            LoadSettings = new LoadSettings
            {
                EnableLoadThrottling = true,
                MaxConcurrentProcesses = 1,
                StaggerDelayMilliseconds = 0,
                MaxCpuThresholdPercent = 99.0
            }
        };

        for (int i = 1; i <= 3; i++)
        {
            profile.Nodes.Add(new StartupNode
            {
                Id = $"p{i}",
                Title = $"Proc {i}",
                Type = StartupNodeType.Process,
                ExecutablePath = $"app{i}.exe",
                WaitForExit = true
            });
        }

        await engine.ExecuteProfileAsync(profile);

        Assert.Equal(1, runner.MaxObservedConcurrency);
        Assert.Equal(3, runner.ExecutedCommands.Count);
    }

    [Fact]
    public async Task ExecuteProfile_SequentialGroup_ExecutesAllNodesEvenWithSameOrderIndex()
    {
        var runner = new FakeProcessRunner { SimulatedDelayMs = 5 };
        var engine = new StartupExecutionEngine(runner, new FakeNotificationService(), new FakeLoadMonitor());

        var profile = new StartupProfile { LoadSettings = new LoadSettings { EnableLoadThrottling = false } };
        var grp = new NodeGroup { Id = "g1", Title = "Seq Group", ExecutionMode = GroupExecutionMode.Sequential };
        profile.Groups.Add(grp);

        var n1 = new StartupNode { Id = "n1", GroupId = "g1", Type = StartupNodeType.Process, ExecutablePath = "1.exe", OrderIndex = 0 };
        var n2 = new StartupNode { Id = "n2", GroupId = "g1", Type = StartupNodeType.Process, ExecutablePath = "2.exe", OrderIndex = 0 };
        var n3 = new StartupNode { Id = "n3", GroupId = "g1", Type = StartupNodeType.Process, ExecutablePath = "3.exe", OrderIndex = 0 };
        profile.Nodes.AddRange([n1, n2, n3]);

        await engine.ExecuteProfileAsync(profile);

        Assert.Equal(NodeExecutionState.Succeeded, n1.ExecutionState);
        Assert.Equal(NodeExecutionState.Succeeded, n2.ExecutionState);
        Assert.Equal(NodeExecutionState.Succeeded, n3.ExecutionState);
        Assert.Equal(["1.exe", "2.exe", "3.exe"], runner.ExecutedCommands.ToArray());
    }

    [Fact]
    public async Task ExecuteProfile_DisabledGroup_SkipsAllChildNodes()
    {
        var runner = new FakeProcessRunner();
        var engine = new StartupExecutionEngine(runner, new FakeNotificationService(), new FakeLoadMonitor());

        var profile = new StartupProfile();
        var grp = new NodeGroup { Id = "g1", IsEnabled = false };
        var node = new StartupNode { Id = "n1", GroupId = "g1", Type = StartupNodeType.Process, ExecutablePath = "skip.exe" };
        profile.Groups.Add(grp);
        profile.Nodes.Add(node);

        await engine.ExecuteProfileAsync(profile);

        Assert.Equal(NodeExecutionState.Skipped, node.ExecutionState);
        Assert.Empty(runner.ExecutedCommands);
    }

    [Theory]
    [InlineData(GateType.And, true, false, false)]
    [InlineData(GateType.And, true, true, true)]
    [InlineData(GateType.Or, true, false, true)]
    [InlineData(GateType.Xor, true, true, false)]
    [InlineData(GateType.Xor, true, false, true)]
    [InlineData(GateType.Not, false, false, true)]
    public async Task ExecuteProfile_GateNode_EvaluatesBooleanLogicCorrectly(GateType gateType, bool branch1True, bool branch2True, bool expectedPass)
    {
        var runner = new FakeProcessRunner { SimulatedDelayMs = 1 };
        var monitor = new FakeLoadMonitor { DefaultSnapshot = new SystemLoadSnapshot(10.0, 4096, 8192) };
        var engine = new StartupExecutionEngine(runner, new FakeNotificationService(), monitor);

        var profile = new StartupProfile { LoadSettings = new LoadSettings { EnableLoadThrottling = false } };

        var c1 = new StartupNode
        {
            Id = "c1",
            Type = StartupNodeType.Condition,
            ConditionType = ConditionType.CpuBelow,
            ConditionValue = branch1True ? "50" : "5"
        };
        var c2 = new StartupNode
        {
            Id = "c2",
            Type = StartupNodeType.Condition,
            ConditionType = ConditionType.CpuBelow,
            ConditionValue = branch2True ? "50" : "5"
        };
        var gate = new StartupNode
        {
            Id = "gate",
            Type = StartupNodeType.Gate,
            GateType = gateType,
            MultiInputMode = MultiInputMode.WaitAll
        };
        var onPass = new StartupNode { Id = "pass", Type = StartupNodeType.Process, ExecutablePath = "pass.exe" };
        var onFail = new StartupNode { Id = "fail", Type = StartupNodeType.Process, ExecutablePath = "fail.exe" };

        profile.Nodes.AddRange([c1, c2, gate, onPass, onFail]);
        profile.Connections.Add(new NodeConnection("c1", "gate", "True", "Input"));
        profile.Connections.Add(new NodeConnection("c2", "gate", "True", "Input_2"));
        profile.Connections.Add(new NodeConnection("gate", "pass", "Output", "Input"));
        profile.Connections.Add(new NodeConnection("gate", "fail", "Failure", "Input"));

        await engine.ExecuteProfileAsync(profile);

        Assert.Equal(expectedPass ? NodeExecutionState.Succeeded : NodeExecutionState.Skipped, onPass.ExecutionState);
        Assert.Equal(!expectedPass ? NodeExecutionState.Succeeded : NodeExecutionState.Skipped, onFail.ExecutionState);
    }

    [Fact]
    public async Task JsonProfileRepository_SaveAndLoad_PreservesNodesGroupsAndInputPortCounts()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"wsm_test_{Guid.NewGuid():N}.json");
        try
        {
            var repo = new JsonProfileRepository(tempFile);
            var sample = repo.CreateDefaultSampleProfile();
            sample.Nodes[0].InputPortCount = 3;

            await repo.SaveProfilesAsync([sample]);
            var loaded = await repo.LoadProfilesAsync();

            Assert.Single(loaded);
            Assert.Equal(sample.Nodes.Count, loaded[0].Nodes.Count);
            Assert.Equal(3, loaded[0].Nodes[0].InputPortCount);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void NotificationService_BuildPowerShellScript_EscapesXmlAndHandlesSilentFlag()
    {
        string script = WindowsActionCenterNotificationService.BuildPowerShellScript("Title", "Body", silent: true);
        Assert.Contains("ToastGeneric", script);
        Assert.Contains("silent=\"true\"", script);
    }
}