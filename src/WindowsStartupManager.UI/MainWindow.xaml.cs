using System.Windows;
using Microsoft.Win32;
using WindowsStartupManager.UI.ViewModels;

namespace WindowsStartupManager.UI;

/// <summary>
/// Interaction logic for MainWindow.xaml
/// </summary>
public partial class MainWindow : Window
{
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
        // Parse startup command-line arguments
        var args = Environment.GetCommandLineArgs();
        bool autorun = args.Any(a => string.Equals(a, "--autorun", StringComparison.OrdinalIgnoreCase));
        bool minimized = args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));

        if (minimized)
        {
            WindowState = WindowState.Minimized;
        }

        // Check for --profile <name>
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
            // If launched at Windows startup, wait briefly for desktop environment to settle then run profile
            await Task.Delay(1500);
            if (ViewModel.RunGraphCommand.CanExecute(null))
            {
                ViewModel.RunGraphCommand.Execute(null);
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

        if (dlg.ShowDialog(this) == true)
        {
            if (ViewModel.SelectedNode != null)
            {
                ViewModel.SelectedNode.Model.ExecutablePath = dlg.FileName;
                if (string.IsNullOrWhiteSpace(ViewModel.SelectedNode.Title) || ViewModel.SelectedNode.Title.StartsWith("Новый") || ViewModel.SelectedNode.Title.StartsWith("Запуск"))
                {
                    ViewModel.SelectedNode.Title = System.IO.Path.GetFileNameWithoutExtension(dlg.FileName);
                }
            }
        }
    }
}