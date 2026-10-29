using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using WindowsStartupManager.Core.Models;

namespace WindowsStartupManager.Core.Services;

public interface IProfileRepository
{
    Task<List<StartupProfile>> LoadProfilesAsync();
    Task SaveProfilesAsync(List<StartupProfile> profiles);
    StartupProfile CreateDefaultSampleProfile();
}

public class JsonProfileRepository : IProfileRepository
{
    private readonly string _storagePath;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    public JsonProfileRepository(string? customPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customPath))
        {
            _storagePath = customPath;
        }
        else
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string folder = Path.Combine(appData, "WindowsStartupManager");
            Directory.CreateDirectory(folder);
            _storagePath = Path.Combine(folder, "profiles.json");
        }
    }

    public async Task<List<StartupProfile>> LoadProfilesAsync()
    {
        if (!File.Exists(_storagePath))
        {
            var defaultList = new List<StartupProfile> { CreateDefaultSampleProfile() };
            await SaveProfilesAsync(defaultList).ConfigureAwait(false);
            return defaultList;
        }

        try
        {
            string json = await File.ReadAllTextAsync(_storagePath).ConfigureAwait(false);
            var profiles = JsonSerializer.Deserialize<List<StartupProfile>>(json, JsonOptions);
            if (profiles == null || profiles.Count == 0)
            {
                var defaultList = new List<StartupProfile> { CreateDefaultSampleProfile() };
                await SaveProfilesAsync(defaultList).ConfigureAwait(false);
                return defaultList;
            }

            bool migrated = false;
            foreach (var p in profiles)
            {
                if (EnsureSingleEntryPoint(p))
                {
                    migrated = true;
                }
            }

            if (migrated)
            {
                await SaveProfilesAsync(profiles).ConfigureAwait(false);
            }

            return profiles;
        }
        catch
        {
            return [CreateDefaultSampleProfile()];
        }
    }

    public static bool EnsureSingleEntryPoint(StartupProfile profile)
    {
        bool changed = false;
        var startNode = profile.Nodes.FirstOrDefault(n => n.Type == StartupNodeType.Start);

        if (startNode == null)
        {
            // Find current root nodes before adding Start
            var existingTargets = profile.Connections.Select(c => c.TargetNodeId).ToHashSet();
            var formerRoots = profile.Nodes.Where(n => !existingTargets.Contains(n.Id)).ToList();

            double minX = profile.Nodes.Count > 0 ? profile.Nodes.Min(n => n.X) : 400;
            double avgY = profile.Nodes.Count > 0 ? profile.Nodes.Average(n => n.Y) : 220;

            startNode = new StartupNode
            {
                Id = "node_system_start",
                Title = "Старт системы (Точка входа)",
                Description = "Единая точка входа: отсюда запускаются все цепочки правил",
                Type = StartupNodeType.Start,
                X = Math.Max(40, minX - 340),
                Y = Math.Max(80, Math.Round(avgY)),
                OrderIndex = 0
            };

            // If existing nodes are too close to X=40, shift them right to make room for Start
            if (minX < 340 && profile.Nodes.Count > 0)
            {
                double shiftX = 360 - minX;
                foreach (var n in profile.Nodes) n.X += shiftX;
                foreach (var g in profile.Groups) g.X += shiftX;
                startNode.X = 40;
            }

            profile.Nodes.Insert(0, startNode);

            foreach (var root in formerRoots)
            {
                profile.Connections.Insert(0, new NodeConnection(startNode.Id, root.Id, "Output", "Input"));
            }

            changed = true;
        }

        // Ensure multi-input connections on any node use distinct TargetPort names ("Input", "Input_2", ...)
        foreach (var node in profile.Nodes)
        {
            var incoming = profile.Connections.Where(c => c.TargetNodeId == node.Id).ToList();
            if (incoming.Count > 1)
            {
                for (int i = 0; i < incoming.Count; i++)
                {
                    string expectedPort = i == 0 ? "Input" : $"Input_{i + 1}";
                    if (incoming[i].TargetPort != expectedPort)
                    {
                        incoming[i].TargetPort = expectedPort;
                        changed = true;
                    }
                }
                if (node.InputPortCount < incoming.Count)
                {
                    node.InputPortCount = incoming.Count;
                    changed = true;
                }
            }
        }

        return changed;
    }

    public async Task SaveProfilesAsync(List<StartupProfile> profiles)
    {
        string dir = Path.GetDirectoryName(_storagePath) ?? string.Empty;
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tempPath = _storagePath + ".tmp";
        string json = JsonSerializer.Serialize(profiles, JsonOptions);
        await File.WriteAllTextAsync(tempPath, json).ConfigureAwait(false);
        File.Move(tempPath, _storagePath, overwrite: true);
    }

    public StartupProfile CreateDefaultSampleProfile()
    {
        var profile = new StartupProfile
        {
            Id = "default-profile",
            Name = "Стандартный запуск Windows",
            Description = "Сбалансированный запуск от единой точки входа с контролем нагрузки, папками и уведомлениями",
            IsDefault = true,
            LoadSettings = new LoadSettings
            {
                EnableLoadThrottling = true,
                MaxCpuThresholdPercent = 75.0,
                MaxConcurrentProcesses = 2,
                StaggerDelayMilliseconds = 1200
            }
        };

        // Node 0: Single System Entry Point
        var nStart = new StartupNode
        {
            Id = "node_system_start",
            Title = "Старт системы (Точка входа)",
            Description = "Единая точка старта всех последовательностей при входе в Windows",
            Type = StartupNodeType.Start,
            X = 50,
            Y = 230,
            OrderIndex = 0
        };

        // Node 1: Startup Greeting Notification
        var nNotifyStart = new StartupNode
        {
            Id = "node_notify_start",
            Title = "Уведомление о старте",
            Description = "Отправляет приветственное уведомление в Центр событий",
            Type = StartupNodeType.Notification,
            NotificationTitle = "Windows Startup Manager",
            NotificationMessage = "Оптимизированный запуск системы начат...",
            NotificationSeverity = NotificationSeverity.Info,
            X = 390,
            Y = 230,
            OrderIndex = 1
        };

        // Node 2: Initial boot delay
        var nDelayOS = new StartupNode
        {
            Id = "node_delay_os",
            Title = "Задержка стабилизации ОС",
            Description = "Пауза 2.5 сек для снижения пика загрузки Windows",
            Type = StartupNodeType.Delay,
            DelayMilliseconds = 2500,
            X = 730,
            Y = 230,
            OrderIndex = 2
        };

        // Node 3: Internet Connectivity Check (Top branch)
        var nCheckNet = new StartupNode
        {
            Id = "node_check_net",
            Title = "Проверка Интернета",
            Description = "Проверяет наличие подключения к глобальной сети",
            Type = StartupNodeType.Condition,
            ConditionType = ConditionType.InternetAvailable,
            X = 1090,
            Y = 70,
            OrderIndex = 3
        };

        // Node 4: Offline Notification (Top-Right branch on False)
        var nNotifyOffline = new StartupNode
        {
            Id = "node_notify_offline",
            Title = "Автономный режим",
            Description = "Уведомление об отсутствии Интернета",
            Type = StartupNodeType.Notification,
            NotificationTitle = "Сетевое предупреждение",
            NotificationMessage = "Интернет недоступен, облачные сервисы отложены.",
            NotificationSeverity = NotificationSeverity.Warning,
            X = 1460,
            Y = 40,
            OrderIndex = 4
        };

        // Group 1: Background Tools & Services (Bottom branch folder)
        var devGroup = new NodeGroup
        {
            Id = "group_background_services",
            Title = "Фоновые сервисы и утилиты",
            Description = "Папка фоновых задач с контролем нагрузки",
            X = 1065,
            Y = 330,
            Width = 685,
            Height = 270,
            ColorHex = "#2563EB",
            IsEnabled = true,
            ExecutionMode = GroupExecutionMode.Parallel
        };

        // Node 5: Load Guard Node inside Group
        var nLoadGuard = new StartupNode
        {
            Id = "node_load_guard",
            Title = "Контроль нагрузки CPU",
            Description = "Ждет снижения нагрузки CPU ниже 70%",
            Type = StartupNodeType.LoadGuard,
            MaxCpuPercent = 70.0,
            MinRamMb = 1024,
            CooldownWaitSeconds = 20,
            GroupId = devGroup.Id,
            X = 1090,
            Y = 385,
            OrderIndex = 5
        };

        // Node 6: Loop Node inside Group
        var nLoopCheck = new StartupNode
        {
            Id = "node_loop_health",
            Title = "Цикл проверки служб",
            Description = "Повтор 3 раза с интервалом 1.5 сек",
            Type = StartupNodeType.Loop,
            LoopType = LoopType.ForCount,
            LoopMaxIterations = 3,
            LoopDelayMs = 1500,
            GroupId = devGroup.Id,
            X = 1460,
            Y = 385,
            OrderIndex = 6
        };

        // Node 7: Multi-Input Convergence Node
        var nAppLaunch = new StartupNode
        {
            Id = "node_converged_app",
            Title = "Запуск рабочих приложений",
            Description = "Срабатывает когда Сеть доступна И CPU разгружен",
            Type = StartupNodeType.Process,
            ExecutablePath = "cmd.exe",
            Arguments = "/c echo Startup rules verified successfully",
            WindowMode = ProcessWindowMode.Hidden,
            WaitForExit = true,
            MultiInputMode = MultiInputMode.WaitAll,
            InputPortCount = 2,
            X = 1830,
            Y = 230,
            OrderIndex = 7
        };

        // Node 8: Final Completion Notification
        var nFinalNotice = new StartupNode
        {
            Id = "node_final_notify",
            Title = "Финиш автозапуска",
            Description = "Финальное уведомление об успешном завершении плана",
            Type = StartupNodeType.Notification,
            NotificationTitle = "Windows Startup Manager",
            NotificationMessage = "Все правила запуска успешно выполнены!",
            NotificationSeverity = NotificationSeverity.Success,
            X = 2190,
            Y = 230,
            OrderIndex = 8
        };

        profile.Nodes.AddRange([
            nStart,
            nNotifyStart,
            nDelayOS,
            nCheckNet,
            nNotifyOffline,
            nLoadGuard,
            nLoopCheck,
            nAppLaunch,
            nFinalNotice
        ]);

        profile.Groups.Add(devGroup);

        profile.Connections.Add(new NodeConnection(nStart.Id, nNotifyStart.Id, "Output", "Input"));
        profile.Connections.Add(new NodeConnection(nNotifyStart.Id, nDelayOS.Id, "Output", "Input"));
        profile.Connections.Add(new NodeConnection(nDelayOS.Id, nCheckNet.Id, "Output", "Input"));
        profile.Connections.Add(new NodeConnection(nDelayOS.Id, nLoadGuard.Id, "Output", "Input"));
        profile.Connections.Add(new NodeConnection(nCheckNet.Id, nNotifyOffline.Id, "False", "Input"));
        profile.Connections.Add(new NodeConnection(nCheckNet.Id, nAppLaunch.Id, "True", "Input"));
        profile.Connections.Add(new NodeConnection(nLoadGuard.Id, nLoopCheck.Id, "Output", "Input"));
        profile.Connections.Add(new NodeConnection(nLoopCheck.Id, nAppLaunch.Id, "Completed", "Input_2"));
        profile.Connections.Add(new NodeConnection(nAppLaunch.Id, nFinalNotice.Id, "Output", "Input"));

        return profile;
    }
}