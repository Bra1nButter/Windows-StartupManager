using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using WindowsStartupManager.Core.Models;

namespace WindowsStartupManager.UI.Converters;

public class StateToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush IdleBrush = new((Color)ColorConverter.ConvertFromString("#27272A"));
    private static readonly SolidColorBrush WaitingBrush = new((Color)ColorConverter.ConvertFromString("#0284C7"));
    private static readonly SolidColorBrush RunningBrush = new((Color)ColorConverter.ConvertFromString("#D97706"));
    private static readonly SolidColorBrush SucceededBrush = new((Color)ColorConverter.ConvertFromString("#059669"));
    private static readonly SolidColorBrush FailedBrush = new((Color)ColorConverter.ConvertFromString("#DC2626"));
    private static readonly SolidColorBrush SkippedBrush = new((Color)ColorConverter.ConvertFromString("#52525B"));
    private static readonly SolidColorBrush PausedBrush = new((Color)ColorConverter.ConvertFromString("#7C3AED"));

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is NodeExecutionState state)
        {
            return state switch
            {
                NodeExecutionState.WaitingDependencies => WaitingBrush,
                NodeExecutionState.Running => RunningBrush,
                NodeExecutionState.Succeeded => SucceededBrush,
                NodeExecutionState.Failed => FailedBrush,
                NodeExecutionState.Skipped => SkippedBrush,
                NodeExecutionState.Paused => PausedBrush,
                _ => IdleBrush
            };
        }
        return IdleBrush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
}

public class NodeTypeToColorConverter : IValueConverter
{
    private static readonly SolidColorBrush ProcessBrush = new((Color)ColorConverter.ConvertFromString("#2563EB"));      // Blue
    private static readonly SolidColorBrush DelayBrush = new((Color)ColorConverter.ConvertFromString("#D97706"));        // Amber
    private static readonly SolidColorBrush NotificationBrush = new((Color)ColorConverter.ConvertFromString("#8B5CF6")); // Purple
    private static readonly SolidColorBrush ConditionBrush = new((Color)ColorConverter.ConvertFromString("#059669"));    // Emerald
    private static readonly SolidColorBrush LoopBrush = new((Color)ColorConverter.ConvertFromString("#DB2777"));         // Pink
    private static readonly SolidColorBrush LoadGuardBrush = new((Color)ColorConverter.ConvertFromString("#0D9488"));    // Teal
    private static readonly SolidColorBrush GateBrush = new((Color)ColorConverter.ConvertFromString("#EA580C"));         // Orange
    private static readonly SolidColorBrush DefaultBrush = new((Color)ColorConverter.ConvertFromString("#4F46E5"));

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is StartupNodeType type)
        {
            return type switch
            {
                StartupNodeType.Process => ProcessBrush,
                StartupNodeType.Delay => DelayBrush,
                StartupNodeType.Notification => NotificationBrush,
                StartupNodeType.Condition => ConditionBrush,
                StartupNodeType.Loop => LoopBrush,
                StartupNodeType.LoadGuard => LoadGuardBrush,
                StartupNodeType.Gate => GateBrush,
                _ => DefaultBrush
            };
        }
        return DefaultBrush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
}

public class NodeTypeToIconConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is StartupNodeType type)
        {
            return type switch
            {
                StartupNodeType.Process => "⚙",
                StartupNodeType.Delay => "⏱",
                StartupNodeType.Notification => "🔔",
                StartupNodeType.Condition => "🔀",
                StartupNodeType.Loop => "🔁",
                StartupNodeType.LoadGuard => "🛡",
                StartupNodeType.Gate => "⚡",
                StartupNodeType.UserPrompt => "💬",
                _ => "📦"
            };
        }
        return "📦";
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
}

public class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; } = false;

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool b = value is bool val && val;
        if (Invert) b = !b;
        return b ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
}

public class NullToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; } = false;

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool isNull = value == null;
        if (Invert) isNull = !isNull;
        return isNull ? Visibility.Collapsed : Visibility.Visible;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
}

public class NodeTypeToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is StartupNodeType actualType && parameter != null)
        {
            if (parameter is StartupNodeType expectedType)
            {
                return actualType == expectedType ? Visibility.Visible : Visibility.Collapsed;
            }

            string paramStr = parameter.ToString() ?? string.Empty;
            if (Enum.TryParse<StartupNodeType>(paramStr, out var parsed))
            {
                return actualType == parsed ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        return Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
}
