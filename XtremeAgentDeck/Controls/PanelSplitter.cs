using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace XtremeAgentDeck.Controls;

/// <summary>
/// A thin handle on a panel's edge that resizes it: drag it, or reach it with Tab and move it with the arrow keys
/// (Shift for bigger steps, Home and End for the smallest and largest size, Enter for the default). A double-click puts
/// the panel back to its default size. It shows faintly under the pointer, with a resize cursor, and a screen reader
/// reads it as a splitter with a value.
/// <para>
/// It holds only a number: <see cref="Value"/>, kept between <see cref="Minimum"/> and <see cref="Maximum"/>. The page
/// gives the panel that size, sets the limits when a drag starts (<see cref="Starting"/>), and keeps the size when a
/// move ends (<see cref="Committed"/>). The drag can be driven without a pointer through <see cref="BeginDrag"/>,
/// <see cref="DragTo"/> and <see cref="EndDrag"/>.
/// </para>
/// </summary>
public sealed partial class PanelSplitter : UserControl
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(PanelSplitter), new PropertyMetadata(0d));

    public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(
        nameof(Minimum), typeof(double), typeof(PanelSplitter), new PropertyMetadata(0d));

    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum), typeof(double), typeof(PanelSplitter), new PropertyMetadata(double.MaxValue));

    public static readonly DependencyProperty DefaultValueProperty = DependencyProperty.Register(
        nameof(DefaultValue), typeof(double), typeof(PanelSplitter), new PropertyMetadata(0d));

    public static readonly DependencyProperty IsVerticalProperty = DependencyProperty.Register(
        nameof(IsVertical), typeof(bool), typeof(PanelSplitter), new PropertyMetadata(true, (d, _) => ((PanelSplitter)d).OnShapeChanged()));

    public static readonly DependencyProperty PanelAfterProperty = DependencyProperty.Register(
        nameof(PanelAfter), typeof(bool), typeof(PanelSplitter), new PropertyMetadata(true));

    /// <summary>How far one arrow key press moves the handle.</summary>
    public double SmallStep { get; set; } = 16;

    /// <summary>How far one arrow key press with Shift moves the handle.</summary>
    public double LargeStep { get; set; } = 64;

    private readonly Grid _area;
    private readonly Border _grip;
    private bool _hovered;
    private double? _dragFrom;

    public PanelSplitter()
    {
        IsTabStop = true;
        UseSystemFocusVisuals = true;
        _grip = new Border
        {
            Background = Lookup("AccentFillColorDefaultBrush") ?? new SolidColorBrush(Microsoft.UI.Colors.SteelBlue),
            CornerRadius = new CornerRadius(1),
            Opacity = 0,
            IsHitTestVisible = false,
        };

        // Transparent, not empty: the whole handle takes the pointer, not only the line.
        _area = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Children = { _grip } };
        Content = _area;
        OnShapeChanged();

        PointerEntered += (_, _) => { _hovered = true; ShowGrip(); };
        PointerExited += (_, _) => { _hovered = false; ShowGrip(); };
        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += OnPointerEnded;
        PointerCanceled += OnPointerEnded;
        PointerCaptureLost += OnPointerEnded;
        DoubleTapped += (_, e) => { Reset(); e.Handled = true; };
        GotFocus += (_, _) => ShowGrip();
        LostFocus += (_, _) => ShowGrip();
    }

    /// <summary>The panel's size, in pixels: its width, or its height for a handle on a top edge.</summary>
    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    /// <summary>The smallest size the panel may have.</summary>
    public double Minimum
    {
        get => (double)GetValue(MinimumProperty);
        set => SetValue(MinimumProperty, value);
    }

    /// <summary>The largest size the panel may have now.</summary>
    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    /// <summary>The size a double-click or Enter puts back.</summary>
    public double DefaultValue
    {
        get => (double)GetValue(DefaultValueProperty);
        set => SetValue(DefaultValueProperty, value);
    }

    /// <summary>True for a handle on a side edge (it changes a width); false for one on a top edge (a height).</summary>
    public bool IsVertical
    {
        get => (bool)GetValue(IsVerticalProperty);
        set => SetValue(IsVerticalProperty, value);
    }

    /// <summary>True when the panel is after the handle (right of it, or below it): dragging toward the start grows it.</summary>
    public bool PanelAfter
    {
        get => (bool)GetValue(PanelAfterProperty);
        set => SetValue(PanelAfterProperty, value);
    }

    /// <summary>True while a drag is under way.</summary>
    public bool IsDragging => _dragFrom is not null;

    /// <summary>A move is about to start: the page sets <see cref="Minimum"/> and <see cref="Maximum"/> for it.</summary>
    public event EventHandler? Starting;

    /// <summary>The size changed, during a drag or from a key: the page gives the panel the new size.</summary>
    public event EventHandler<double>? ValueChanged;

    /// <summary>A move ended: the page keeps the size. Null when the panel went back to its default.</summary>
    public event EventHandler<double?>? Committed;

    // ── Driven without a pointer (and by the pointer handlers below) ────────────

    /// <summary>Starts a drag from the panel's current size.</summary>
    public void BeginDrag()
    {
        Starting?.Invoke(this, EventArgs.Empty);
        _dragFrom = Value;
        ShowGrip();
    }

    /// <summary>
    /// Moves the handle <paramref name="offset"/> pixels from where the drag started: positive is right (or down).
    /// </summary>
    public void DragTo(double offset)
    {
        if (_dragFrom is not { } from)
        {
            return;
        }

        SetSize(from + (PanelAfter ? -offset : offset));
    }

    /// <summary>Ends the drag and keeps the size.</summary>
    public void EndDrag()
    {
        if (_dragFrom is null)
        {
            return;
        }

        _dragFrom = null;
        ShowGrip();
        Committed?.Invoke(this, Value);
    }

    /// <summary>Moves the handle by whole steps: positive is right (or down).</summary>
    public void Step(double pixels)
    {
        Starting?.Invoke(this, EventArgs.Empty);
        SetSize(Value + (PanelAfter ? -pixels : pixels));
        Committed?.Invoke(this, Value);
    }

    /// <summary>Gives the panel a size, within the limits, and keeps it.</summary>
    public void SetAndKeep(double size)
    {
        Starting?.Invoke(this, EventArgs.Empty);
        SetSize(size);
        Committed?.Invoke(this, Value);
    }

    /// <summary>Puts the panel back to its default size.</summary>
    public void Reset()
    {
        Starting?.Invoke(this, EventArgs.Empty);
        _dragFrom = null;
        SetSize(DefaultValue);
        ShowGrip();
        Committed?.Invoke(this, null);
    }

    private void SetSize(double size)
    {
        var max = Math.Max(Minimum, Maximum);
        var clamped = Math.Round(Math.Clamp(double.IsFinite(size) ? size : DefaultValue, Minimum, max));
        if (clamped == Value)
        {
            return;
        }

        var old = Value;
        Value = clamped;
        ValueChanged?.Invoke(this, clamped);
        if (FrameworkElementAutomationPeer.FromElement(this) is PanelSplitterAutomationPeer peer)
        {
            peer.RaisePropertyChangedEvent(RangeValuePatternIdentifiers.ValueProperty, old, clamped);
        }
    }

    // ── Pointer ─────────────────────────────────────────────────────────────────

    private double _pointerStart;

    private double Along(PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(null).Position;
        return IsVertical ? point.X : point.Y;
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.Pointer.PointerDeviceType == PointerDeviceType.Mouse)
        {
            return;
        }

        if (CapturePointer(e.Pointer))
        {
            _pointerStart = Along(e);
            BeginDrag();
            e.Handled = true;
        }
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (IsDragging)
        {
            DragTo(Along(e) - _pointerStart);
            e.Handled = true;
        }
    }

    private void OnPointerEnded(object sender, PointerRoutedEventArgs e)
    {
        if (IsDragging)
        {
            ReleasePointerCapture(e.Pointer);
            EndDrag();
            e.Handled = true;
        }
    }

    // ── Keyboard ────────────────────────────────────────────────────────────────

    protected override void OnKeyDown(KeyRoutedEventArgs e)
    {
        var shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (PressKey(e.Key, shift))
        {
            e.Handled = true;
        }
        else
        {
            base.OnKeyDown(e);
        }
    }

    /// <summary>
    /// What a key does on the handle: the arrows along it move it a step (a bigger one with Shift), Home and End take the
    /// panel to its smallest and largest size, Enter back to its default. False for any other key.
    /// </summary>
    public bool PressKey(VirtualKey key, bool shift = false)
    {
        var step = shift ? LargeStep : SmallStep;
        switch (key)
        {
            case VirtualKey.Left when IsVertical:
            case VirtualKey.Up when !IsVertical:
                Step(-step);
                return true;
            case VirtualKey.Right when IsVertical:
            case VirtualKey.Down when !IsVertical:
                Step(step);
                return true;
            case VirtualKey.Home:
                Starting?.Invoke(this, EventArgs.Empty);
                SetAndKeep(Minimum);
                return true;
            case VirtualKey.End:
                Starting?.Invoke(this, EventArgs.Empty);
                SetAndKeep(Maximum);
                return true;
            case VirtualKey.Enter:
                Reset();
                return true;
            default:
                return false;
        }
    }

    // ── Looks ───────────────────────────────────────────────────────────────────

    private void OnShapeChanged()
    {
        if (IsVertical)
        {
            Width = 8;
            Height = double.NaN;
            _grip.Width = 3;
            _grip.Height = double.NaN;
            _grip.HorizontalAlignment = HorizontalAlignment.Center;
            _grip.VerticalAlignment = VerticalAlignment.Stretch;
            ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
        }
        else
        {
            Height = 8;
            Width = double.NaN;
            _grip.Height = 3;
            _grip.Width = double.NaN;
            _grip.HorizontalAlignment = HorizontalAlignment.Stretch;
            _grip.VerticalAlignment = VerticalAlignment.Center;
            ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeNorthSouth);
        }
    }

    /// <summary>Faint under the pointer, clear while dragging or focused from the keyboard.</summary>
    private void ShowGrip() => _grip.Opacity = IsDragging || FocusState == FocusState.Keyboard ? 0.9 : _hovered ? 0.4 : 0;

    /// <summary>How visible the handle's line is now: 0 when out of sight.</summary>
    public double GripOpacity => _grip.Opacity;

    /// <summary>The cursor the pointer shows over the handle.</summary>
    public InputSystemCursorShape? CursorShape => (ProtectedCursor as InputSystemCursor)?.CursorShape;

    /// <summary>Shows the handle as the pointer would when it rests on it (for checks without a pointer).</summary>
    public void Hover(bool over)
    {
        _hovered = over;
        ShowGrip();
    }

    private static Brush? Lookup(string key) =>
        Application.Current?.Resources.TryGetValue(key, out var found) == true ? found as Brush : null;

    protected override AutomationPeer OnCreateAutomationPeer() => new PanelSplitterAutomationPeer(this);
}

/// <summary>A splitter to a screen reader: its name, and its size as a value it can change.</summary>
public sealed partial class PanelSplitterAutomationPeer(PanelSplitter owner) : FrameworkElementAutomationPeer(owner), IRangeValueProvider
{
    private PanelSplitter Splitter => (PanelSplitter)Owner;

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Thumb;

    protected override string GetLocalizedControlTypeCore() => "splitter";

    protected override string GetClassNameCore() => nameof(PanelSplitter);

    protected override bool IsKeyboardFocusableCore() => true;

    protected override object GetPatternCore(PatternInterface patternInterface) =>
        patternInterface == PatternInterface.RangeValue ? this : base.GetPatternCore(patternInterface)!;

    public double Value => Splitter.Value;

    public double Minimum => Splitter.Minimum;

    public double Maximum => Splitter.Maximum;

    public double SmallChange => Splitter.SmallStep;

    public double LargeChange => Splitter.LargeStep;

    public bool IsReadOnly => false;

    public void SetValue(double value) => Splitter.SetAndKeep(value);
}
