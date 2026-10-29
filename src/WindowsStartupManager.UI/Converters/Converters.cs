using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using WindowsStartupManager.Core.Models;

namespace WindowsStartupManager.UI.Converters;

public class StateToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush IdleBrush = new((Color)ColorConverter.ConvertFromString("#2E364F"));
    private static readonly SolidColorBrush WaitingBrush = new((Color)ColorConverter.ConvertFromString("#0284C7"));
    private static readonly SolidColorBrush RunningBrush = new((Color)ColorConverter.ConvertFromString("#F59E0B"));
    private static readonly SolidColorBrush SucceededBrush = new((Color)ColorConverter.ConvertFromString("#10B981"));
    private static readonly SolidColorBrush FailedBrush = new((Color)ColorConverter.ConvertFromString("#EF4444"));
    private static readonly SolidColorBrush SkippedBrush = new((Color)ColorConverter.ConvertFromString("#64748B"));
    private static readonly SolidColorBrush PausedBrush = new((Color)ColorConverter.ConvertFromString("#8B5CF6"));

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
    private static readonly SolidColorBrush ProcessBrush = new((Color)ColorConverter.ConvertFromString("#2563EB"));
    private static readonly SolidColorBrush DelayBrush = new((Color)ColorConverter.ConvertFromString("#D97706"));
    private static readonly SolidColorBrush NotificationBrush = new((Color)ColorConverter.ConvertFromString("#7C3AED"));
    private static readonly SolidColorBrush ConditionBrush = new((Color)ColorConverter.ConvertFromString("#059669"));
    private static readonly SolidColorBrush LoopBrush = new((Color)ColorConverter.ConvertFromString("#DB2777"));
    private static readonly SolidColorBrush LoadGuardBrush = new((Color)ColorConverter.ConvertFromString("#0D9488"));
    private static readonly SolidColorBrush GateBrush = new((Color)ColorConverter.ConvertFromString("#EA580C"));
    private static readonly SolidColorBrush PromptBrush = new((Color)ColorConverter.ConvertFromString("#4F46E5"));
    private static readonly SolidColorBrush StartBrush = new((Color)ColorConverter.ConvertFromString("#0284C7"));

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
                StartupNodeType.UserPrompt => PromptBrush,
                StartupNodeType.Start => StartBrush,
                _ => PromptBrush
            };
        }
        return PromptBrush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
}

public class HexToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush DefaultGroupBrush = new((Color)ColorConverter.ConvertFromString("#2563EB"));

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is string hex && !string.IsNullOrWhiteSpace(hex))
        {
            try
            {
                var color = (Color)ColorConverter.ConvertFromString(hex);
                if (parameter is string alphaParam && byte.TryParse(alphaParam, out byte alpha))
                {
                    color = Color.FromArgb(alpha, color.R, color.G, color.B);
                }
                return new SolidColorBrush(color);
            }
            catch { }
        }
        return DefaultGroupBrush;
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
                StartupNodeType.Start => "🚀",
                _ => "📦"
            };
        }
        return "📦";
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
}

public class LogLevelToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush DebugBrush = new((Color)ColorConverter.ConvertFromString("#94A3B8"));
    private static readonly SolidColorBrush InfoBrush = new((Color)ColorConverter.ConvertFromString("#38BDF8"));
    private static readonly SolidColorBrush WarnBrush = new((Color)ColorConverter.ConvertFromString("#FBBF24"));
    private static readonly SolidColorBrush ErrorBrush = new((Color)ColorConverter.ConvertFromString("#F87171"));

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is LogLevel level)
        {
            return level switch
            {
                LogLevel.Debug => DebugBrush,
                LogLevel.Warning => WarnBrush,
                LogLevel.Error => ErrorBrush,
                _ => InfoBrush
            };
        }
        return InfoBrush;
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