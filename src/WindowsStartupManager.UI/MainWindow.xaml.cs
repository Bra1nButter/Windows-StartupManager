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