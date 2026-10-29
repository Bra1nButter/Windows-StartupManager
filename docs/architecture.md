# Архитектура Windows Startup Manager

## 1. Обзор системы

**Windows Startup Manager** — десктопное приложение на платформе **.NET 10 (WPF)**, предназначенное для интеллектуального управления запуском программ (`.exe`), пакетных файлов (`.bat`, `.cmd`), скриптов PowerShell (`.ps1`) и системных команд при старте операционной системы Windows.

Приложение построено по принципам **Clean Architecture** и **MVVM**, разделяя доменную логику исполнения направленных ациклических графов (**DAG**) и адаптивный графический интерфейс.

---

## 2. Структура решения и проектов

Решение состоит из трех изолированных проектов:

```text
WindowsStartupManager.slnx
│
├── src/WindowsStartupManager.Core/          # Доменная модель, сервисы ОС и движок исполнения DAG
│   ├── Models/
│   │   ├── Enums.cs                         # StartupNodeType (вкл. Start), MultiInputMode, ConditionType...
│   │   ├── StartupNode.cs                   # Модель узла графа + сохраняемое число входов InputPortCount
│   │   ├── NodeConnection.cs                # Направленная связь между выходным и входным портами
│   │   ├── NodeGroup.cs                     # Модель папки (группы узлов) с координатами и режимом запуска
│   │   ├── StartupProfile.cs                # Профиль запуска, поиск корневых узлов от точки входа Start
│   │   ├── LoadSettings.cs                  # Конфигурация глобального троттлинга нагрузки CPU и RAM
│   │   └── ExecutionModels.cs               # NodeExecutionResult и записи журнала ExecutionLogEntry
│   ├── Engine/
│   │   └── StartupExecutionEngine.cs        # Асинхронный движок исполнения профиля и изолированных узлов
│   └── Services/
│       ├── SystemLoadMonitor.cs             # Прямой Win32 P/Invoke мониторинг CPU и физической памяти
│       ├── NotificationService.cs           # Регистрация AUMID в HKCU и отправка Toast в Центр уведомлений
│       ├── StartupRegistryService.cs        # Интеграция с HKCU\Run, сканирование HKLM\Run и shell:startup
│       ├── ProcessRunner.cs                 # Запуск процессов, UAC-элевация, обёртка для .ps1 скриптов
│       └── ProfileRepository.cs             # Атомарное JSON-хранилище и авто-миграция точки входа Start
│
├── src/WindowsStartupManager.UI/            # Графический интерфейс студии (WPF, .NET 10, Nodify 7.3)
│   ├── ViewModels/
│   │   ├── ViewModelBase.cs                 # Базовая реализация INotifyPropertyChanged
│   │   ├── RelayCommand.cs                  # Команды ICommand с поддержкой параметров и CanExecute
│   │   ├── ConnectorViewModel.cs            # Входные и выходные пины с непрерывным трекингом Anchor
│   │   ├── ConnectionViewModel.cs           # Связь между пинами, авто-скрытие при сворачивании папок
│   │   ├── NodeViewModel.cs                 # Реактивная обертка узла, витрина читаемости, смещение пинов
│   │   ├── GroupViewModel.cs                # Умная папка: управление составом, сворачивание, цвета, размеры
│   │   └── MainWindowViewModel.cs           # Координатор представлений, Compound Auto-Layout, контекстные действия
│   ├── Converters/
│   │   └── Converters.cs                    # Конвертеры состояний, цветов типов, HexToBrush и уровней логов
│   ├── App.xaml / App.xaml.cs               # Кастомная тёмная дизайн-система (без стилей Windows Forms)
│   └── MainWindow.xaml / MainWindow.xaml.cs # Адаптивное главное окно, обработчики перетаскивания папок и хоткеев
│
└── tests/WindowsStartupManager.Core.Tests/  # Модульные тесты (xUnit, .NET 10)
    └── EngineTests.cs                       # Тесты цепочек, WaitAll/WaitAny, условий, циклов, шлюзов, троттлинга
```

---

## 3. Ключевые архитектурные компоненты

### 3.1. Движок исполнения (`StartupExecutionEngine`)
- **Единая точка входа (`StartupNodeType.Start`)**: Метод `StartupProfile.GetRootNodes()` находит узел `Start` и запускает волну исполнения по всем исходящим от него связям (с сохранением обратной совместимости для профилей без `Start`).
- **Изолированное тестирование**: Помимо полного запуска профиля (`ExecuteProfileAsync`), движок предоставляет метод `ExecuteNodeIsolatedAsync` для мгновенной проверки отдельного узла или отдельной папки из UI.
- **Динамический контроль параллельности**: При каждом запуске профиля создается `SemaphoreSlim`, инициализированный значением `profile.LoadSettings.MaxConcurrentProcesses`.
- **Разрешение множественных входов (`MultiInputMode`)**:
  - `WaitAll` (**AND**): узел ожидает поступления успешных сигналов по всем входящим связям; если хотя бы одна входящая ветвь помечена как `Skipped` или `Inactive`, узел также пропускается.
  - `WaitAny` (**OR**): узел стартует при первом активном сигнале (защищен от повторного запуска через `ConcurrentHashSet<string> executedNodes`). Пропускается только в том случае, если **все** входящие ветви оказались неактивными/пропущенными.
- **Управление потоком**: Поддерживает потокобезопасную паузу (`Pause()`), возобновление (`Resume()`) через `ManualResetEventSlim` и кооперативную отмену (`Stop()`) через `CancellationTokenSource`.

### 3.2. Мониторинг ресурсов (`WindowsSystemLoadMonitor`)
Использует прямые системные вызовы Win32 API (не зависящие от языка локализации Windows и счетчиков PDH):
- `kernel32.dll!GetSystemTimes` — вычисление дельты времени `Idle`, `Kernel` и `User` между замерами для точного определения загрузки CPU (%).
- `kernel32.dll!GlobalMemoryStatusEx` — получение доступного (`ullAvailPhys`) и полного (`ullTotalPhys`) объема оперативной памяти в МБ.

### 3.3. Служба уведомлений (`WindowsActionCenterNotificationService`)
- Автоматически регистрирует идентификатор приложения `AppUserModelId` (`WindowsStartupManager.App`) в ветке текущего пользователя `HKCU\Software\Classes\AppUserModelId\WindowsStartupManager.App` (без запроса прав администратора), что является обязательным требованием Windows 10/11 для показа тостов от непакетированных (unpackaged) WPF-приложений.
- Формирует валидный `ToastGeneric` XML, кодирует его в Base64 (исключая проблемы экранирования кавычек и спецсимволов) и вызывает WinRT `ToastNotificationManager`.

### 3.4. Единое векторное пространство холста и миникарты (`CanvasElements`)
- В `MainWindowViewModel` поддерживается синхронизированная коллекция `CanvasElements`, объединяющая папки (`GroupViewModel` с `ZIndex = -10`) и узлы (`NodeViewModel` с `ZIndex = 10`).
- Размещение папок и узлов в едином слое `ItemsSource` контрола `NodifyEditor` и `Minimap` гарантирует:
  1. Синхронное масштабирование папок и узлов при любом значении `ViewportZoom`.
  2. Отображение как узлов, так и полупрозрачных цветных зон папок на миникарте.
  3. Исключение растеризации и размытия текста на малых масштабах за счет отказа от `BitmapEffect`/`DropShadowEffect` и включения `TextOptions.TextFormattingMode="Ideal"`.
- Для предотвращения перезаписи размеров папки контейнером `ItemContainer` свойство `ActualSize` (`OneWayToSource`) привязано к `RenderedSize` (которое обновляет габариты только у `NodeViewModel` и игнорируется у `GroupViewModel`).

### 3.5. Иерархический алгоритм автораскладки (`Compound DAG Auto-Layout`)
Метод `AutoLayoutGraph()` реализует двухфазную блочную раскладку:
1. **Внутренняя фаза папок**: Для каждой папки строится локальный подграф её узлов с учетом высоты шапки папки (`60px`) и внутренних отступов (`26px`), вычисляются относительные смещения узлов и точные внешние габариты папки `(Width, Height)`.
2. **Макро-фаза холста**: Папки (как неделимые макро-блоки) и свободные узлы распределяются по топологическим столбцам. Ширина каждого столбца определяется самым широким блоком в нём плюс маршрутный коридор `95px`. Внутри столбцов блоки сортируются по барицентру (средней высоте входящих связей), после чего запускается геометрический детектор коллизий, сдвигающий блоки/папки по вертикали, если через них проходит транзитная стрелка.