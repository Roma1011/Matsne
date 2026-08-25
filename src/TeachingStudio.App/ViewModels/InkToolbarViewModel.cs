using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using System.Windows.Media;
using TeachingStudio.App.Mvvm;
using TeachingStudio.App.Views;
using TeachingStudio.Core.Studio;

namespace TeachingStudio.App.ViewModels;

/// <summary>
/// The Drawing card under the scenes: pen on/off, tool, colour, size, undo/redo and clear for Teaching Studio's own
/// drawing layer (<see cref="InkOverlayWindow"/>). The choice of tool, colour and size is remembered in studio.json.
/// </summary>
public sealed class InkToolbarViewModel : ObservableObject
{
    private static readonly (string Name, string Hex)[] Palette =
    [
        ("Red", "#FF3B30"), ("Orange", "#FF9500"), ("Yellow", "#FFD60A"), ("Green", "#34C759"), ("Teal", "#00C7BE"),
        ("Blue", "#0A84FF"), ("Purple", "#BF5AF2"), ("Pink", "#FF2D92"), ("White", "#FFFFFF"), ("Black", "#111111"),
    ];

    private static readonly (string Name, double Width, double Dot)[] Sizes = [("Thin", 3, 6), ("Medium", 5, 10), ("Thick", 9, 15)];

    private readonly StudioController _studio;
    private readonly InkOverlayWindow _layer;
    private readonly Action<bool> _drawingChanged;
    /// <summary>
    /// The text tool is on. It is not remembered: over the windows it is for one text, then the tool before it
    /// returns. Otherwise a later click, into a password box for example, would open a new text that students read.
    /// </summary>
    private bool _text;
    private string _drawHotkey = "";
    private string _clearHotkey = "";

    public InkToolbarViewModel(StudioController studio, InkOverlayWindow layer, Action<bool> drawingChanged)
    {
        _studio = studio;
        _layer = layer;
        _drawingChanged = drawingChanged;

        var ink = studio.Config.Ink;
        if (Palette.All(p => !p.Hex.Equals(ink.Color, StringComparison.OrdinalIgnoreCase))) ink.Color = Palette[0].Hex;
        if (Sizes.All(s => s.Width != ink.Width)) ink.Width = Sizes[1].Width;

        foreach (var (name, tool, icon) in new[]
                 {
                     ("Pen", InkTool.Pen, "\uE76D"), ("Highlighter", InkTool.Highlighter, "\uE7E6"), ("Eraser", InkTool.Eraser, "\uE75C"),
                     ("Text — click where it should stand and type; Esc or a click elsewhere finishes it, and the tool before comes back. Click a text to change it, drag it to move it.", InkTool.Text, "\uE8D2"),
                 })
            Tools.Add(new InkToolOption(name, tool, icon, new RelayCommand(() => SelectTool(tool))));
        // Shapes are drawn by dragging (Shift: square, circle, straight angles) and stay selected for moving and resizing.
        // Their buttons show small drawings: the icon font has no rectangle, ellipse, line or arrow outline.
        foreach (var (name, tool, outline) in new[]
                 {
                     ("Rectangle — drag to draw, Shift for a square", InkTool.Rectangle, "M2.5,3.5 H13.5 V12.5 H2.5 Z"),
                     ("Ellipse — drag to draw, Shift for a circle", InkTool.Ellipse, "M2.5,8 A5.5,5 0 1 1 13.5,8 A5.5,5 0 1 1 2.5,8 Z"),
                     ("Line — drag to draw, Shift for straight angles", InkTool.Line, "M3,13 L13,3"),
                     ("Arrow — drag from the tail to the tip, Shift for straight angles", InkTool.Arrow, "M3,13 L13,3 M6.5,3 H13 V9.5"),
                 })
        {
            var geometry = Geometry.Parse(outline);
            geometry.Freeze();
            Shapes.Add(new InkToolOption(name, tool, "", new RelayCommand(() => SelectTool(tool))) { Outline = geometry });
        }
        foreach (var (name, hex) in Palette)
            Colors.Add(new InkColorOption(name, hex, new RelayCommand(() => SelectColor(hex))));
        foreach (var (name, width, dot) in Sizes)
            SizeOptions.Add(new InkSizeOption(name, width, dot, new RelayCommand(() => SelectSize(width))));

        ToggleDrawingCommand = new RelayCommand(() => IsDrawing = !IsDrawing);
        UndoCommand = new RelayCommand(Undo, () => _layer.CanUndo);
        RedoCommand = new RelayCommand(Redo, () => _layer.CanRedo);
        ClearCommand = new RelayCommand(Clear, () => _layer.HasInk);
        ToggleInkVisibleCommand = new RelayCommand(() => IsInkVisible = !IsInkVisible);

        _layer.InkChanged += () => CommandManager.InvalidateRequerySuggested();
        _layer.ShapeSelectionChanged += () => ShapeSelectionChanged?.Invoke();
        _layer.TypingChanged += () =>
        {
            OnPropertyChanged(nameof(StatusText));
            TypingChanged?.Invoke();
            // Afterwards: the text may be ending because another tool is being chosen right now.
            if (!_layer.IsTyping) System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(() =>
            {
                if (!_layer.IsTyping && _layer.Page == InkPage.Screen) LeaveText();
            });
        };
        ToggleFadeCommand = new RelayCommand(() => Fades = !Fades);
        _layer.Fades = ink.Fade;
        Apply(save: false);
    }

    public ObservableCollection<InkToolOption> Tools { get; } = [];
    public ObservableCollection<InkToolOption> Shapes { get; } = [];
    public ObservableCollection<InkColorOption> Colors { get; } = [];
    public ObservableCollection<InkSizeOption> SizeOptions { get; } = [];

    public ICommand ToggleDrawingCommand { get; }
    public ICommand UndoCommand { get; }
    public ICommand RedoCommand { get; }
    public ICommand ClearCommand { get; }
    public ICommand ToggleInkVisibleCommand { get; }
    public ICommand ToggleFadeCommand { get; }

    /// <summary>Ink over a window disappears by itself.</summary>
    public bool Fades
    {
        get => _layer.Fades;
        set
        {
            if (_layer.Fades == value) return;
            _layer.Fades = value;
            _studio.Config.Ink.Fade = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StatusText));
            Save();
        }
    }

    /// <summary>The tool in use now.</summary>
    private InkTool Tool => _text ? InkTool.Text : _studio.Config.Ink.Tool;

    /// <summary>From text back to the tool before it.</summary>
    public void LeaveText()
    {
        if (!_text) return;
        _text = false;
        Apply(save: false);
    }

    public string FadeToolTip =>
        "Disappearing ink: what you draw goes away by itself 3 seconds after the last stroke. Text, and everything on the whiteboard, stays.";

    public bool IsDrawing
    {
        get => _layer.IsDrawing;
        set
        {
            if (_layer.IsDrawing == value) return;
            _layer.IsDrawing = value;
            if (!value) LeaveText();
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsInkVisible));
            OnPropertyChanged(nameof(DrawText));
            OnPropertyChanged(nameof(StatusText));
            _drawingChanged(value);
        }
    }

    public bool IsInkVisible
    {
        get => _layer.IsInkVisible;
        set
        {
            _layer.IsInkVisible = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(VisibilityText));
            OnPropertyChanged(nameof(VisibilityIcon));
            OnPropertyChanged(nameof(VisibilityToolTip));
            OnPropertyChanged(nameof(StatusText));
        }
    }

    public string DrawText => IsDrawing ? "Drawing" : "Draw";
    public string VisibilityText => IsInkVisible ? "Hide ink" : "Show ink";
    public string VisibilityToolTip => IsInkVisible
        ? "Hide ink: the ink disappears for you and the students, but is kept. Click again to show it."
        : "Show ink: bring the hidden ink back.";
    public string VisibilityIcon => IsInkVisible ? "\uED1A" : "\uE890";

    /// <summary>Global hotkeys, shown on the card; set by the main view model when hotkeys are registered.</summary>
    public string DrawHotkey
    {
        get => _drawHotkey;
        set { if (Set(ref _drawHotkey, value)) { OnPropertyChanged(nameof(StatusText)); OnPropertyChanged(nameof(DrawToolTip)); } }
    }

    public string ClearHotkey
    {
        get => _clearHotkey;
        set { if (Set(ref _clearHotkey, value)) OnPropertyChanged(nameof(ClearToolTip)); }
    }

    public string DrawToolTip =>
        "Draw on any window: the ink appears on the student output exactly where you draw." +
        (DrawHotkey.Length == 0 ? "" : $" {DrawHotkey} turns the pen on and off.") +
        " Keyboard and clicker keep going to PowerPoint while you draw.";

    public string ClearToolTip => "Remove all ink (Undo brings it back)." + (ClearHotkey.Length == 0 ? "" : $" Hotkey: {ClearHotkey}.");

    public string StatusText =>
        _layer.IsTyping
            ? "Type your text. Esc or a click elsewhere finishes it; Enter starts a new line."
            : IsDrawing && Tool == InkTool.Text
            ? "Text on — click where the text should stand and type. Click a text to change it, drag it to move it · Esc: pen off."
            : IsDrawing && Fades && Tool != InkTool.Eraser
            ? "Pen on, disappearing ink — what you draw goes away 3 seconds after the last stroke. Esc: pen off."
            : IsDrawing && InkOverlayWindow.IsShapeTool(_studio.Config.Ink.Tool)
            ? "Shapes on — drag to draw (Shift: square, circle, 45°). Drag a selected shape to move it, its handles to resize it. Delete removes it · Esc lets go, then turns the pen off · Ctrl+Z: undo."
            : IsDrawing
            ? "Pen on — draw anywhere on screen. Esc: pen off · Ctrl+Z: undo · Ctrl+Y: redo. Teaching Studio and the taskbar stay clickable."
            : !IsInkVisible
                ? "Ink hidden from you and the students. Show ink brings it back."
                : $"Pen off — clicks go to your apps, the ink stays on screen.{(DrawHotkey.Length == 0 ? "" : $" {DrawHotkey} turns the pen on.")}";

    /// <summary>Raised when a shape gets selected or lets go (Delete is taken only while one is selected).</summary>
    public event Action? ShapeSelectionChanged;

    public bool HasSelectedShape => _layer.HasSelectedShape;

    /// <summary>Raised when typing on the screen starts or ends (Ctrl+Z belongs to the text meanwhile).</summary>
    public event Action? TypingChanged;

    public bool IsTyping => _layer.IsTyping;

    /// <summary>Esc: finishes the text or lets go of the selected shape first; otherwise turns the pen off.</summary>
    public void Escape()
    {
        if (_layer.IsTyping) _layer.EndText();
        else if (_layer.HasSelectedShape) _layer.ClearSelection();
        else IsDrawing = false;
    }

    public void DeleteSelectedShape() => _layer.DeleteSelectedShape();

    public void Undo() => _layer.Undo();
    public void Redo() => _layer.Redo();
    public void Clear() => _layer.Clear();

    private void SelectTool(InkTool tool)
    {
        _text = tool == InkTool.Text;
        if (!_text) _studio.Config.Ink.Tool = tool;
        else if (_studio.Config.Ink.Tool is InkTool.Eraser or InkTool.Text) _studio.Config.Ink.Tool = InkTool.Pen; // what follows the text
        Apply(save: true);
        IsDrawing = true;
    }

    private void SelectColor(string hex)
    {
        var ink = _studio.Config.Ink;
        ink.Color = hex;
        if (Tool == InkTool.Eraser) ink.Tool = InkTool.Pen;
        Apply(save: true);
        IsDrawing = true;
    }

    private void SelectSize(double width)
    {
        _studio.Config.Ink.Width = width;
        if (Tool == InkTool.Eraser) _studio.Config.Ink.Tool = InkTool.Pen;
        Apply(save: true);
        IsDrawing = true;
    }

    private void Apply(bool save)
    {
        var ink = _studio.Config.Ink;
        _layer.SetPen(Tool, (Color)ColorConverter.ConvertFromString(ink.Color), ink.Width);
        foreach (var t in Tools.Concat(Shapes)) t.IsActive = t.Tool == Tool;
        OnPropertyChanged(nameof(StatusText));
        foreach (var c in Colors) c.IsActive = c.Hex.Equals(ink.Color, StringComparison.OrdinalIgnoreCase);
        foreach (var s in SizeOptions) s.IsActive = s.Width == ink.Width;
        if (save) Save();
    }

    private void Save()
    {
        try { _studio.SaveConfig(); } catch (IOException) { /* remembered next time something is saved */ }
    }
}

public sealed class InkToolOption(string name, InkTool tool, string icon, ICommand selectCommand) : ObservableObject
{
    private bool _isActive;
    public string Name { get; } = name;
    public InkTool Tool { get; } = tool;
    public string Icon { get; } = icon;
    public ICommand SelectCommand { get; } = selectCommand;
    public bool IsActive { get => _isActive; set => Set(ref _isActive, value); }
    /// <summary>Drawing on a shape tool's button (16×16), instead of an icon-font glyph.</summary>
    public Geometry? Outline { get; init; }
}

public sealed class InkColorOption(string name, string hex, ICommand selectCommand) : ObservableObject
{
    private bool _isActive;
    public string Name { get; } = name;
    public string Hex { get; } = hex;
    public Brush Brush { get; } = Freeze(new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)));
    public ICommand SelectCommand { get; } = selectCommand;
    public bool IsActive { get => _isActive; set => Set(ref _isActive, value); }

    private static Brush Freeze(Brush b)
    {
        b.Freeze();
        return b;
    }
}

public sealed class InkSizeOption(string name, double width, double dot, ICommand selectCommand) : ObservableObject
{
    private bool _isActive;
    public string Name { get; } = name;
    public double Width { get; } = width;
    /// <summary>Diameter of the dot that shows the size on the button.</summary>
    public double Dot { get; } = dot;
    public ICommand SelectCommand { get; } = selectCommand;
    public bool IsActive { get => _isActive; set => Set(ref _isActive, value); }
}
