using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;
using TeachingStudio.Core.Studio;

namespace TeachingStudio.App.Services;

/// <summary>The panel's colours: dark, light, or whatever Windows uses. They change at once, also in open windows.</summary>
public static class PanelThemes
{
    private static ResourceDictionary? _palette;
    private static PanelTheme _chosen;
    private static bool _listening;

    public static bool IsDark { get; private set; } = true;

    public static void Apply(PanelTheme theme)
    {
        _chosen = theme;
        var dark = theme == PanelTheme.Dark || (theme == PanelTheme.Windows && WindowsIsDark());
        if (_palette is null || dark != IsDark) Show(dark);
        if (_listening) return;
        _listening = true;
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category == UserPreferenceCategory.General && _chosen == PanelTheme.Windows)
                Application.Current?.Dispatcher.BeginInvoke(() => Apply(_chosen));
        };
    }

    private static void Show(bool dark)
    {
        IsDark = dark;
        var app = Application.Current;
        app.ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;
        var palette = new ResourceDictionary { Source = new Uri($"pack://application:,,,/TeachingStudio;component/Themes/{(dark ? "Dark" : "Light")}.xaml") };
        // Last, so its colours win over those of Windows' theme.
        var all = app.Resources.MergedDictionaries;
        if (_palette is not null) all.Remove(_palette);
        else foreach (var first in all.Where(d => d.Source?.OriginalString.EndsWith("Themes/Dark.xaml", StringComparison.Ordinal) == true).ToList()) all.Remove(first);
        all.Add(palette);
        _palette = palette;
    }

    private static bool WindowsIsDark() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;
}

/// <summary>
/// The colour of a state ("Live", "Missing", "Error"), by its name: <c>app:StateColor.Of="{Binding State}"</c>. It fills
/// shapes and borders and colours text, and follows a change of the panel's theme.
/// </summary>
public static class StateColor
{
    public static readonly DependencyProperty OfProperty =
        DependencyProperty.RegisterAttached("Of", typeof(object), typeof(StateColor), new PropertyMetadata(null, OnChanged));

    public static object? GetOf(DependencyObject o) => o.GetValue(OfProperty);
    public static void SetOf(DependencyObject o, object? value) => o.SetValue(OfProperty, value);

    private static void OnChanged(DependencyObject o, DependencyPropertyChangedEventArgs e)
    {
        var brush = BrushName(e.NewValue?.ToString());
        switch (o)
        {
            case Shape shape: shape.SetResourceReference(Shape.FillProperty, brush); break;
            case Border border: border.SetResourceReference(Border.BackgroundProperty, brush); break;
            case TextBlock text: text.SetResourceReference(TextBlock.ForegroundProperty, brush); break;
            case Run run: run.SetResourceReference(TextElement.ForegroundProperty, brush); break;
        }
    }

    public static string BrushName(string? state) => state switch
    {
        "Live" or "Ready" or "Connected" or "Success" or "Good" => "LiveBrush",
        "Warning" or "Missing" or "Unassigned" or "Connecting" => "WarnBrush",
        "Error" or "NotInObs" or "Disconnected" => "ErrorBrush",
        _ => "MutedBrush",
    };
}
