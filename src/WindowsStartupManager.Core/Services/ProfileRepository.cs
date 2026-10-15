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
            return profiles;
        }
        catch
        {
            return [CreateDefaultSampleProfile()];
        }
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
            Description = "Сбалансированный запуск с контролем нагрузки, группами, логикой и уведомлениями",
            IsDefault = true,
            LoadSettings = new LoadSettings
            {
                EnableLoadThrottling = true,
                MaxCpuThresholdPercent = 75.0,
                MaxConcurrentProcesses = 2,
                StaggerDelayMilliseconds = 1200
            }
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
            X = 80,
            Y = 120,
            OrderIndex = 1
        };

        // Node 2: Initial boot delay (allow OS desktop settle)
        var nDelayOS = new StartupNode
        {
            Id = "node_delay_os",
            Title = "Задержка стабилизации",
            Description = "Пауза 2.5 сек для снижения пика загрузки Windows",
            Type = StartupNodeType.Delay,
            DelayMilliseconds = 2500,
            X = 360,
            Y = 120,
            OrderIndex = 2
        };

        // Node 3: Internet Connectivity Check (Condition Node)
        var nCheckNet = new StartupNode
        {
            Id = "node_check_net",
            Title = "Проверка сети",
            Description = "Проверяет наличие подключения к Интернету",
            Type = StartupNodeType.Condition,
            ConditionType = ConditionType.InternetAvailable,
            X = 640,
            Y = 120,
            OrderIndex = 3
        };

        // Node 4: Offline Notification (on False)
        var nNotifyOffline = new StartupNode
        {
            Id = "node_notify_offline",
            Title = "Автономный режим",
            Description = "Уведомление об отсутствии Интернета",
            Type = StartupNodeType.Notification,
            NotificationTitle = "Сетевое предупреждение",
            NotificationMessage = "Интернет недоступен, облачные сервисы отложены.",
            NotificationSeverity = NotificationSeverity.Warning,
            X = 940,
            Y = 40,
            OrderIndex = 4
        };

        // Group 1: Background Tools & Services (collapsible)
        var devGroup = new NodeGroup
        {
            Id = "group_background_services",
            Title = "Фоновые сервисы и утилиты",
            Description = "Группа фоновых задач с контролем нагрузки",
            X = 620,
            Y = 320,
            Width = 620,
            Height = 320,
            ColorHex = "#2563EB",
            IsEnabled = true,
            ExecutionMode = GroupExecutionMode.Parallel
        };

        // Node 5: Load Guard Node inside Group (limits launch if CPU too high)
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
            X = 650,
            Y = 390,
            OrderIndex = 5
        };

        // Node 6: Loop Node (Retry checking a service / health ping)
        var nLoopCheck = new StartupNode
        {
            Id = "node_loop_health",
            Title = "Цикл проверки сервиса",
            Description = "Повтор 3 раза с интервалом 1.5 сек",
            Type = StartupNodeType.Loop,
            LoopType = LoopType.ForCount,
            LoopMaxIterations = 3,
            LoopDelayMs = 1500,
            GroupId = devGroup.Id,
            X = 960,
            Y = 390,
            OrderIndex = 6
        };

        // Node 7: Multi-Input Convergence Node (Requires BOTH Internet check True AND Load Guard!)
        var nAppLaunch = new StartupNode
        {
            Id = "node_converged_app",
            Title = "Запуск рабочих приложений",
            Description = "Запускается только после соблюдения условий: Сеть доступна И CPU разгружен",
            Type = StartupNodeType.Process,
            ExecutablePath = "cmd.exe",
            Arguments = "/c echo Startup rules verified successfully",
            WindowMode = ProcessWindowMode.Hidden,
            WaitForExit = true,
            MultiInputMode = MultiInputMode.WaitAll, // MULTI-INPUT AND LOGIC!
            X = 1320,
            Y = 220,
            OrderIndex = 7
        };

        // Node 8: Final Completion Notification
        var nFinalNotice = new StartupNode
        {
            Id = "node_final_notify",
            Title = "Финиш запуска",
            Description = "Финальное уведомление об успешном завершении плана запуска",
            Type = StartupNodeType.Notification,
            NotificationTitle = "Windows Startup Manager",
            NotificationMessage = "Все правила запуска успешно выполнены!",
            NotificationSeverity = NotificationSeverity.Success,
            X = 1620,
            Y = 220,
            OrderIndex = 8
        };

        profile.Nodes.AddRange([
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

        // Connections:
        // 1. NotifyStart -> DelayOS
        profile.Connections.Add(new NodeConnection(nNotifyStart.Id, nDelayOS.Id, "Output", "Input"));

        // 2. DelayOS -> CheckNet
        profile.Connections.Add(new NodeConnection(nDelayOS.Id, nCheckNet.Id, "Output", "Input"));

        // 3. DelayOS -> LoadGuard (starts load guard in parallel after OS delay)
        profile.Connections.Add(new NodeConnection(nDelayOS.Id, nLoadGuard.Id, "Output", "Input"));

        // 4. CheckNet [False] -> NotifyOffline
        profile.Connections.Add(new NodeConnection(nCheckNet.Id, nNotifyOffline.Id, "False", "Input"));

        // 5. CheckNet [True] -> Converged App (Input 1)
        profile.Connections.Add(new NodeConnection(nCheckNet.Id, nAppLaunch.Id, "True", "Input"));

        // 6. LoadGuard -> LoopCheck
        profile.Connections.Add(new NodeConnection(nLoadGuard.Id, nLoopCheck.Id, "Output", "Input"));

        // 7. LoopCheck -> Converged App (Input 2 - MULTI INPUT CONVERGENCE!)
        profile.Connections.Add(new NodeConnection(nLoopCheck.Id, nAppLaunch.Id, "Completed", "Input"));

        // 8. Converged App -> FinalNotice
        profile.Connections.Add(new NodeConnection(nAppLaunch.Id, nFinalNotice.Id, "Output", "Input"));

        return profile;
    }
}
