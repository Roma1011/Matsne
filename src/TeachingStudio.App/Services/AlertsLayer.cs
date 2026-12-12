using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using TeachingStudio.Core.Obs;

namespace TeachingStudio.App.Services;

/// <summary>What happened on the channel, in the viewers' words.</summary>
/// <param name="Icon">A sign of the icon font.</param>
/// <param name="Name">Who it was.</param>
/// <param name="What">What they did.</param>
/// <param name="Message">What they wrote with it; empty for nothing.</param>
public sealed record AlertCard(string Icon, string Name, string What, string Message = "");

/// <summary>Alerts over the viewers' picture: each one comes in, stays a few seconds and goes, and the next one waits for it.</summary>
internal sealed class AlertsLayer
{
    /// <summary>The card is drawn in this size and then fitted into the place the user gave it.</summary>
    internal const double Width = 760, Height = 190;
    /// <summary>More than these are never kept waiting: after a raid with a hundred followers the newest ones count.</summary>
    private const int MostWaiting = 20;
    internal static TimeSpan Stays { get; set; } = TimeSpan.FromSeconds(6);

    private readonly Viewbox _place = new() { Stretch = Stretch.Uniform, IsHitTestVisible = false };
    private readonly Grid _room = new() { Width = Width, Height = Height };
    private readonly Border _card;
    private readonly TextBlock _icon, _name, _what, _message;
    private readonly TranslateTransform _move = new();
    private readonly Queue<AlertCard> _waiting = [];
    private readonly DispatcherTimer _timer = new();
    private AlertCard? _sample;

    public AlertsLayer()
    {
        _icon = new TextBlock { FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets, Segoe UI Symbol"), FontSize = 52, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _name = Text(46, FontWeights.Bold, Colors.White);
        _what = Text(30, FontWeights.SemiBold, Color.FromRgb(0xC9, 0xC6, 0xDA));
        _message = Text(26, FontWeights.Normal, Color.FromRgb(0xC9, 0xC6, 0xDA));
        var sign = new Border
        {
            Width = 110, Height = 110, CornerRadius = new CornerRadius(55), Margin = new Thickness(0, 0, 28, 0), Child = _icon, VerticalAlignment = VerticalAlignment.Center,
            Background = new LinearGradientBrush(Color.FromRgb(0x9A, 0x6B, 0xFF), Color.FromRgb(0xFF, 0x8A, 0x3D), 45),
        };
        DockPanel.SetDock(sign, Dock.Left);
        _card = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x14, 0x13, 0x1D)), CornerRadius = new CornerRadius(28), Padding = new Thickness(30, 22, 40, 24),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, RenderTransform = _move, Visibility = Visibility.Collapsed,
            Child = new DockPanel { Children = { sign, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _name, _what, _message } } } },
        };
        _room.Children.Add(_card);
        _place.Child = _room;
        _timer.Tick += (_, _) => Next();
    }

    public UIElement Element => _place;
    public AlertCard? Shown { get; private set; }

    /// <param name="box">The place the user gave it.</param>
    /// <param name="width">The width of the picture.</param>
    public void Place(Box box, double width)
    {
        // A short name leaves room: the card stands at the side of the picture it is near.
        var middle = (box.X + box.W / 2) / width;
        _card.HorizontalAlignment = middle < 0.4 ? HorizontalAlignment.Left : middle > 0.6 ? HorizontalAlignment.Right : HorizontalAlignment.Center;
        (_place.Width, _place.Height) = (box.W, box.H);
        Canvas.SetLeft(_place, box.X);
        Canvas.SetTop(_place, box.Y);
    }

    public void Show(AlertCard card)
    {
        while (_waiting.Count >= MostWaiting) _waiting.Dequeue();
        _waiting.Enqueue(card);
        if (Shown is null || ReferenceEquals(Shown, _sample)) Next();
    }

    public void ShowSample(AlertCard? card)
    {
        _sample = card;
        if (_timer.IsEnabled) return; // a real one is on show; the sample comes after it
        if (card is null) Leave();
        else Enter(card);
    }

    public void Clear()
    {
        _waiting.Clear();
        _timer.Stop();
        _sample = null;
        Shown = null;
        _card.Visibility = Visibility.Collapsed;
    }

    private void Next()
    {
        _timer.Stop();
        if (_waiting.TryDequeue(out var card))
        {
            Enter(card);
            _timer.Interval = Stays;
            _timer.Start();
        }
        else if (_sample is not null) Enter(_sample);
        else Leave();
    }

    private void Enter(AlertCard card)
    {
        Shown = card;
        (_icon.Text, _name.Text, _what.Text, _message.Text) = (card.Icon, card.Name, card.What, card.Message);
        _message.Visibility = card.Message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _card.Visibility = Visibility.Visible;
        _card.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)));
        _move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-40, 0, TimeSpan.FromMilliseconds(420)) { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.4 } });
    }

    private void Leave()
    {
        if (Shown is null) return;
        Shown = null;
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(260));
        fade.Completed += (_, _) => { if (Shown is null) _card.Visibility = Visibility.Collapsed; };
        _card.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    /// <summary>Long names and messages end with three dots: the card keeps its size.</summary>
    private static TextBlock Text(double size, FontWeight weight, Color color) => new()
    {
        FontSize = size, FontWeight = weight, Foreground = new SolidColorBrush(color), FontFamily = new FontFamily("Segoe UI"), MaxWidth = 540,
        TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap,
    };
}
