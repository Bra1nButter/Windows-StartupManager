using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using WindowsStartupManager.UI.ViewModels;

namespace WindowsStartupManager.UI;

/// <summary>
/// Interaction logic for MainWindow.xaml
/// </summary>
public partial class MainWindow : Window
{
    private bool _autoCompactedSidebars;

    public MainWindowViewModel ViewModel => (MainWindowViewModel)DataContext;

    public MainWindow()
    {
        InitializeComponent();
        var vm = new MainWindowViewModel();
        DataContext = vm;

        Loaded += OnMainWindowLoaded;
    }

    private async void OnMainWindowLoaded(object sender, RoutedEventArgs e)
    {
        var args = Environment.GetCommandLineArgs();
        bool autorun = args.Any(a => string.Equals(a, "--autorun", StringComparison.OrdinalIgnoreCase));
        bool minimized = args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));

        if (minimized)
        {
            WindowState = WindowState.Minimized;
        }

        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--profile", StringComparison.OrdinalIgnoreCase))
            {
                string targetProfileName = args[i + 1];
                var matched = ViewModel.Profiles.FirstOrDefault(p =>
                    string.Equals(p.Name, targetProfileName, StringComparison.OrdinalIgnoreCase));
                if (matched != null)
                {
                    ViewModel.CurrentProfile = matched;
                }
                break;
            }
        }

        if (autorun)
        {
            await Task.Delay(1500);
            if (ViewModel.RunGraphCommand.CanExecute(null))
            {
                ViewModel.RunGraphCommand.Execute(null);
            }
        }
    }

    private void Editor_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;

        // Calculate exact graph coordinates from mouse position on Editor
        Point mousePos = e.GetPosition(Editor);
        double zoom = Math.Max(0.1, Editor.ViewportZoom);
        double graphX = Editor.ViewportLocation.X + mousePos.X / zoom;
        double graphY = Editor.ViewportLocation.Y + mousePos.Y / zoom;
        vm.LastContextMenuGraphLocation = new Point(Math.Round(graphX), Math.Round(graphY));
    }

    private void MainWindow_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;

        if (e.NewSize.Width < 1020 && !_autoCompactedSidebars)
        {
            _autoCompactedSidebars = true;
            vm.IsLeftPanelVisible = false;
        }
        else if (e.NewSize.Width >= 1180 && _autoCompactedSidebars)
        {
            _autoCompactedSidebars = false;
            vm.IsLeftPanelVisible = true;
            vm.IsRightPanelVisible = true;
        }
    }

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;

        bool isTextBoxFocused = Keyboard.FocusedElement is TextBox;

        if (e.Key == Key.F5)
        {
            if (vm.RunGraphCommand.CanExecute(null))
            {
                vm.RunGraphCommand.Execute(null);
                e.Handled = true;
            }
        }
        else if (e.Key == Key.S && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            if (vm.SaveProfileCommand.CanExecute(null))
            {
                vm.SaveProfileCommand.Execute(null);
                e.Handled = true;
            }
        }
        else if (e.Key == Key.D && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control && !isTextBoxFocused)
        {
            if (vm.DuplicateSelectedNodeCommand.CanExecute(null))
            {
                vm.DuplicateSelectedNodeCommand.Execute(null);
                e.Handled = true;
            }
        }
        else if (e.Key == Key.L && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control && !isTextBoxFocused)
        {
            if (vm.AutoLayoutGraphCommand.CanExecute(null))
            {
                vm.AutoLayoutGraphCommand.Execute(null);
                e.Handled = true;
            }
        }
        else if (e.Key == Key.Delete && !isTextBoxFocused)
        {
            if (vm.DeleteSelectedCommand.CanExecute(null))
            {
                vm.DeleteSelectedCommand.Execute(null);
                e.Handled = true;
            }
        }
    }

        private bool _isDraggingGroup;
    private Point _groupDragStartMousePos;
    private Point _initialGroupLocation;
    private GroupViewModel? _draggedGroup;
    private List<(NodeViewModel Node, Point InitialLocation)> _draggedGroupNodes = new();

    private void GroupHeader_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep)
        {
            if (FindVisualParent<Button>(dep) != null || FindVisualParent<CheckBox>(dep) != null)
            {
                return;
            }
        }

        if (sender is FrameworkElement headerElement && headerElement.DataContext is GroupViewModel groupVm)
        {
            _draggedGroup = groupVm;
            ViewModel.SelectedGroup = groupVm;
            _isDraggingGroup = true;
            _initialGroupLocation = groupVm.Location;
            _groupDragStartMousePos = e.GetPosition(Editor);

            _draggedGroupNodes = ViewModel.Nodes
                .Where(n => n.GroupId == groupVm.Id)
                .Select(n => (n, n.Location))
                .ToList();

            headerElement.CaptureMouse();
            e.Handled = true;
        }
    }

    private void GroupHeader_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_isDraggingGroup && _draggedGroup != null && sender is FrameworkElement headerElement && headerElement.IsMouseCaptured)
        {
            Point currentMousePos = e.GetPosition(Editor);
            double zoom = Math.Max(0.05, Editor.ViewportZoom);
            double deltaX = (currentMousePos.X - _groupDragStartMousePos.X) / zoom;
            double deltaY = (currentMousePos.Y - _groupDragStartMousePos.Y) / zoom;

            _draggedGroup.SetLocationDirect(new Point(
                Math.Round(_initialGroupLocation.X + deltaX),
                Math.Round(_initialGroupLocation.Y + deltaY)
            ));

            foreach (var (node, initialLoc) in _draggedGroupNodes)
            {
                node.SetLocationWithoutAutoGroup(new Point(
                    Math.Round(initialLoc.X + deltaX),
                    Math.Round(initialLoc.Y + deltaY)
                ));
            }

            e.Handled = true;
        }
    }

    private void GroupHeader_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isDraggingGroup)
        {
            _isDraggingGroup = false;
            _draggedGroup = null;
            _draggedGroupNodes.Clear();

            if (sender is FrameworkElement headerElement && headerElement.IsMouseCaptured)
            {
                headerElement.ReleaseMouseCapture();
            }

            ViewModel.RefreshGroupMemberships();
            e.Handled = true;
        }
    }

    private void GroupResizeGrip_DragDelta(object sender, System.Windows.Controls.Primitives.DragDeltaEventArgs e)
    {
        if (sender is FrameworkElement thumb && thumb.DataContext is GroupViewModel group)
        {
            double zoom = Math.Max(0.05, Editor.ViewportZoom);
            double newWidth = Math.Max(260, group.Size.Width + e.HorizontalChange / zoom);
            double newHeight = Math.Max(74, group.Size.Height + e.VerticalChange / zoom);
            group.Size = new Size(Math.Round(newWidth), Math.Round(newHeight));
        }
    }

    private static T? FindVisualParent<T>(DependencyObject? child) where T : DependencyObject
    {
        while (child != null)
        {
            if (child is T parent) return parent;
            child = System.Windows.Media.VisualTreeHelper.GetParent(child);
        }
        return null;
    }
    private void BrowseFile_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Выберите исполняемый файл или скрипт для запуска",
            Filter = "Исполняемые файлы (*.exe;*.bat;*.cmd;*.ps1;*.vbs)|*.exe;*.bat;*.cmd;*.ps1;*.vbs|Все файлы (*.*)|*.*",
            CheckFileExists = true
        };

        if (dlg.ShowDialog(this) == true && ViewModel.SelectedNode != null)
        {
            ViewModel.SelectedNode.ExecutablePath = dlg.FileName;
            if (string.IsNullOrWhiteSpace(ViewModel.SelectedNode.WorkingDirectory))
            {
                ViewModel.SelectedNode.WorkingDirectory = Path.GetDirectoryName(dlg.FileName) ?? string.Empty;
            }
            if (string.IsNullOrWhiteSpace(ViewModel.SelectedNode.Title) ||
                ViewModel.SelectedNode.Title.StartsWith("Новый") ||
                ViewModel.SelectedNode.Title.StartsWith("Запуск"))
            {
                ViewModel.SelectedNode.Title = Path.GetFileNameWithoutExtension(dlg.FileName);
            }
        }
    }
}