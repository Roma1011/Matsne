using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using TeachingStudio.Core.Text;

namespace TeachingStudio.App.Services;

/// <summary>What the exercise timer shows.</summary>
/// <param name="Time">mm:ss.</param>
/// <param name="Label">The line above it.</param>
/// <param name="Left">The share of the time that is left, 1 to 0.</param>
/// <param name="Large">In the middle of the picture instead of a corner.</param>
/// <param name="Urgent">Nearly or completely over: another colour.</param>
public sealed record TimerCard(string Time, string Label, double Left, bool Large, bool Urgent);

/// <summary>
/// Cards over the students' picture: a timer (top left, or large in the middle), a message (bottom), a link with its QR
/// code (bottom right) and the name of a picked student (middle). They lie over the scene and the whiteboard and under
/// the break screen, and nothing of them is on the teacher's own screen.
/// </summary>
internal sealed class CardsLayer
{
    private static readonly Color Paper = Color.FromArgb(0xF2, 0x14, 0x13, 0x1D);
    private static readonly Color Soft = Color.FromRgb(0xB4, 0xB1, 0xC6);
    private static readonly Color Violet = Color.FromRgb(0x9A, 0x6B, 0xFF);
    private static readonly Color Amber = Color.FromRgb(0xFF, 0xB0, 0x20);

    private readonly Grid _host = new() { IsHitTestVisible = false };

    private readonly Border _timer = Card(new Thickness(28, 18, 28, 22));
    private readonly TextBlock _timerLabel = Text(24, FontWeights.SemiBold, Soft);
    private readonly TextBlock _timerTime = Text(76, FontWeights.Bold, Colors.White);
    private readonly Border _timerBar = new() { Height = 8, CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Border _timerTrack = new() { Height = 8, CornerRadius = new CornerRadius(4), Background = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)) };
    private TimerCard? _shownTimer;

    private readonly Border _message = Card(new Thickness(0));
    private readonly TextBlock _messageText = Text(44, FontWeights.SemiBold, Colors.White);

    private readonly Border _link = Card(new Thickness(26, 24, 26, 22));
    private readonly TextBlock _linkTitle = Text(28, FontWeights.SemiBold, Colors.White);
    private readonly TextBlock _linkText = Text(24, FontWeights.Normal, Soft);
    private readonly Path _linkCode = new() { Fill = Brushes.Black, Stretch = Stretch.None, SnapsToDevicePixels = true };
    private readonly Border _linkPaper = new() { Background = Brushes.White, CornerRadius = new CornerRadius(12), HorizontalAlignment = HorizontalAlignment.Center };

    private readonly Border _name = Card(new Thickness(90, 44, 90, 60));
    private readonly TextBlock _nameTitle = Text(36, FontWeights.SemiBold, Soft);
    private readonly TextBlock _nameText = Text(120, FontWeights.Bold, Colors.White);

    public CardsLayer()
    {
        // Digits of one width: the time does not jump from side to side.
        Typography.SetNumeralAlignment(_timerTime, FontNumeralAlignment.Tabular);
        _timer.Child = new StackPanel
        {
            Children = { _timerLabel, _timerTime, new Grid { Margin = new Thickness(0, 8, 0, 0), Children = { _timerTrack, _timerBar } } },
        };
        _timerTrack.SizeChanged += (_, _) => SizeTimerBar();

        _message.HorizontalAlignment = HorizontalAlignment.Center;
        _message.VerticalAlignment = VerticalAlignment.Bottom;
        _message.Margin = new Thickness(60, 0, 60, 54);
        _message.MaxWidth = 1400;
        var stripe = new Border { Width = 10, Background = new SolidColorBrush(Violet), CornerRadius = new CornerRadius(20, 0, 0, 20) };
        DockPanel.SetDock(stripe, Dock.Left);
        _messageText.Margin = new Thickness(34, 22, 44, 26);
        _messageText.TextWrapping = TextWrapping.Wrap;
        _messageText.TextAlignment = TextAlignment.Left;
        _message.Child = new DockPanel { Children = { stripe, _messageText } };

        _link.VerticalAlignment = VerticalAlignment.Bottom;
        _link.Margin = new Thickness(48, 0, 48, 54);
        _linkPaper.Child = _linkCode;
        _linkText.TextWrapping = TextWrapping.Wrap;
        _linkText.MaxWidth = 380;
        _linkText.Margin = new Thickness(0, 14, 0, 0);
        _linkTitle.Margin = new Thickness(0, 0, 0, 16);
        _link.Child = new StackPanel { Children = { _linkTitle, _linkPaper, _linkText } };

        _name.HorizontalAlignment = HorizontalAlignment.Center;
        _name.VerticalAlignment = VerticalAlignment.Center;
        _name.MaxWidth = 1700;
        _nameText.TextWrapping = TextWrapping.Wrap;
        _name.Child = new StackPanel { Children = { _nameTitle, _nameText } };

        foreach (var card in new[] { _timer, _message, _link, _name }) _host.Children.Add(card);
    }

    public UIElement Element => _host;

    /// <summary>Texts on show, for tests.</summary>
    public string Shown => string.Join(" | ", new[]
    {
        _shownTimer is { } t ? $"timer {t.Time}{(t.Large ? " large" : "")}" : null,
        IsOn(_message) ? "message " + _messageText.Text : null,
        IsOn(_link) ? "link " + _linkText.Text : null,
        IsOn(_name) ? "name " + _nameText.Text : null,
    }.Where(s => s is not null));

    /// <summary>The message takes this much of the bottom, so the pressed keys go above it.</summary>
    public double BottomTaken => IsOn(_message) ? _message.ActualHeight + 26 : 0;

    public void Size(double width, double height)
    {
        _host.Width = width;
        _host.Height = height;
    }

    public void ShowTimer(TimerCard? card)
    {
        if (card == _shownTimer) return;
        var before = _shownTimer;
        _shownTimer = card;
        if (card is null)
        {
            Hide(_timer);
            return;
        }
        if (before is null || before.Large != card.Large) PlaceTimer(card.Large);
        Set(_timerLabel, card.Label);
        Set(_timerTime, card.Time);
        if (before is null || before.Urgent != card.Urgent)
        {
            _timerTime.Foreground = new SolidColorBrush(card.Urgent ? Amber : Colors.White);
            _timerBar.Background = new SolidColorBrush(card.Urgent ? Amber : Violet);
        }
        SizeTimerBar();
        if (before is null) Show(_timer);
    }

    private void PlaceTimer(bool large)
    {
        _timer.HorizontalAlignment = large ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        _timer.VerticalAlignment = large ? VerticalAlignment.Center : VerticalAlignment.Top;
        _timer.Margin = large ? default : new Thickness(36, 36, 0, 0);
        _timer.Padding = large ? new Thickness(90, 40, 90, 60) : new Thickness(28, 18, 28, 22);
        _timerLabel.FontSize = large ? 48 : 24;
        _timerTime.FontSize = large ? 260 : 76;
        _timerTrack.Height = _timerBar.Height = large ? 16 : 8;
        _timerTrack.CornerRadius = _timerBar.CornerRadius = new CornerRadius(large ? 8 : 4);
    }

    private void SizeTimerBar() => _timerBar.Width = Math.Max(0, _timerTrack.ActualWidth * Math.Clamp(_shownTimer?.Left ?? 0, 0, 1));

    public void ShowMessage(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            Hide(_message);
            return;
        }
        text = text.Trim();
        // Long texts get smaller letters before they get more lines than fit.
        _messageText.FontSize = text.Length switch { <= 90 => 44, <= 220 => 36, _ => 28 };
        Set(_messageText, text);
        if (!IsOn(_message)) Show(_message);
    }

    /// <param name="onTheLeft">The camera has the right corner.</param>
    public void ShowLink(string? link, string title, bool onTheLeft)
    {
        if (string.IsNullOrWhiteSpace(link))
        {
            Hide(_link);
            return;
        }
        _link.HorizontalAlignment = onTheLeft ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        Set(_linkTitle, title);
        Set(_linkText, ShortLink(link));
        var code = QrCode.TryMake(link);
        _linkPaper.Visibility = code is null ? Visibility.Collapsed : Visibility.Visible;
        if (code is not null)
        {
            // Whole pixels per square, so every square is sharp also after the video call compresses the picture.
            var module = Math.Max(4, Math.Floor(360.0 / code.Size));
            _linkCode.Data = QrPicture.Geometry(code, module);
            _linkCode.Width = _linkCode.Height = code.Size * module;
            _linkPaper.Padding = new Thickness(module * 4); // the white border readers need
        }
        if (!IsOn(_link)) Show(_link);
    }

    /// <summary>What is worth reading of an address: without https:// and www., and cut when it is long.</summary>
    internal static string ShortLink(string link)
    {
        var text = link.Trim();
        foreach (var start in new[] { "https://", "http://", "www." })
            if (text.StartsWith(start, StringComparison.OrdinalIgnoreCase)) text = text[start.Length..];
        text = text.TrimEnd('/');
        return text.Length <= 80 ? text : text[..79] + "…";
    }

    public void ShowName(string? name, string title)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            Hide(_name);
            return;
        }
        Set(_nameTitle, title);
        Set(_nameText, name);
        if (!IsOn(_name)) Show(_name);
    }

    public void Clear()
    {
        ShowTimer(null);
        foreach (var card in new[] { _message, _link, _name }) Hide(card);
    }

    // ------------------------------------------------------------------ parts

    private static bool IsOn(Border card) => card.Tag is true;

    private static void Show(Border card)
    {
        card.Tag = true;
        card.Visibility = Visibility.Visible;
        var glide = new CubicEase { EasingMode = EasingMode.EaseOut };
        card.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
        ((TranslateTransform)card.RenderTransform).BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(24, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = glide });
    }

    private static void Hide(Border card)
    {
        if (!IsOn(card)) return;
        card.Tag = false;
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(160));
        fade.Completed += (_, _) => { if (!IsOn(card)) card.Visibility = Visibility.Collapsed; };
        card.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    private static void Set(TextBlock block, string text)
    {
        if (block.Text != text) block.Text = text;
    }

    private static Border Card(Thickness padding) => new()
    {
        Background = new SolidColorBrush(Paper), CornerRadius = new CornerRadius(20), Padding = padding, Visibility = Visibility.Collapsed,
        BorderBrush = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1),
        RenderTransform = new TranslateTransform(),
        // Holds the card apart from a white slide and from a dark editor alike.
        Effect = new DropShadowEffect { BlurRadius = 34, ShadowDepth = 6, Direction = 270, Opacity = 0.45, Color = Colors.Black },
    };

    private static TextBlock Text(double size, FontWeight weight, Color color) => new()
    {
        FontSize = size, FontWeight = weight, Foreground = new SolidColorBrush(color), FontFamily = new FontFamily("Segoe UI"),
        TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
    };
}

/// <summary>Draws a QR code's dark squares.</summary>
public static class QrPicture
{
    public static Geometry Geometry(QrCode code, double module)
    {
        var geometry = new StreamGeometry();
        using (var draw = geometry.Open())
        {
            for (var y = 0; y < code.Size; y++)
                for (var x = 0; x < code.Size; x++)
                {
                    if (!code[x, y]) continue;
                    // Squares next to each other in one piece: no hairlines between them.
                    var end = x;
                    while (end + 1 < code.Size && code[end + 1, y]) end++;
                    draw.BeginFigure(new Point(x * module, y * module), isFilled: true, isClosed: true);
                    draw.PolyLineTo([new Point((end + 1) * module, y * module), new Point((end + 1) * module, (y + 1) * module), new Point(x * module, (y + 1) * module)], isStroked: false, isSmoothJoin: false);
                    x = end;
                }
        }
        geometry.Freeze();
        return geometry;
    }
}
