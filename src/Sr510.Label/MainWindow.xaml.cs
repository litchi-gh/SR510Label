using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Sr510.Core;
using Sr510.Label.Model;

namespace Sr510.Label;

public partial class MainWindow : Window
{
    readonly MainViewModel _vm = new();

    // drag state
    LabelElement? _dragElement;
    Point _dragStart;
    int _dragX0, _dragY0;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm;
        _vm.Rendered += DrawOverlay;
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MainViewModel.Selected) or nameof(MainViewModel.Zoom)) DrawOverlay();
        };
        Loaded += (_, _) =>
        {
            var args = Environment.GetCommandLineArgs();
            if (args.Length > 1 && System.IO.File.Exists(args[1])) _vm.OpenFile(args[1]);
            _vm.RefreshStatusCommand.Execute(null);
        };
        Closing += OnClosing;
        PreviewKeyDown += OnPreviewKeyDown;
    }

    void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_vm.ConfirmDiscard()) e.Cancel = true;
    }

    // ------------------------------------------------------------------ overlay

    Brush Res(string key, Brush fallback) => TryFindResource(key) as Brush ?? fallback;

    void DrawOverlay()
    {
        Overlay.Children.Clear();
        var r = _vm.LastRender;
        if (r == null) return;
        double z = _vm.Zoom;
        Overlay.Width = r.Bitmap.Width * z;
        Overlay.Height = r.Bitmap.Height * z;

        // the physical tape is wider than the printable area: show the unreachable margins in grey
        double tapeDots = r.Tape.WidthMm * TapeSpec.Dpi / 25.4;
        double m = Math.Max(0, (tapeDots - r.Tape.Dots) / 2) * z;
        TapeBorder.Padding = new Thickness(0, m, 0, m);

        var accent = Res("AccentFillColorDefaultBrush", new SolidColorBrush(Color.FromRgb(0, 95, 184)));
        var accentColor = (accent as SolidColorBrush)?.Color ?? Color.FromRgb(0, 95, 184);

        // centre line across the tape
        var mid = r.Bitmap.Height / 2.0 * z;
        Overlay.Children.Add(new Line
        {
            X1 = 0, X2 = Overlay.Width, Y1 = mid, Y2 = mid,
            Stroke = new SolidColorBrush(Color.FromArgb(60, accentColor.R, accentColor.G, accentColor.B)),
            StrokeThickness = 1, StrokeDashArray = [4, 4], IsHitTestVisible = false,
        });

        foreach (var b in r.Bounds)
        {
            bool sel = b.Element == _vm.Selected;
            var rect = new Rectangle
            {
                Width = Math.Max(2, b.Width * z) + 4,
                Height = Math.Max(2, b.Height * z) + 4,
                RadiusX = 3, RadiusY = 3,
                Stroke = sel ? accent : new SolidColorBrush(Color.FromArgb(90, 110, 120, 140)),
                StrokeThickness = sel ? 2 : 1,
                StrokeDashArray = sel ? null : [3, 3],
                Fill = sel ? new SolidColorBrush(Color.FromArgb(24, accentColor.R, accentColor.G, accentColor.B)) : Brushes.Transparent,
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(rect, b.X * z - 2);
            Canvas.SetTop(rect, b.Y * z - 2);
            Overlay.Children.Add(rect);

            if (sel)
            {
                // small corner handles make the selection read as "movable"
                foreach (var (hx, hy) in new[] { (0.0, 0.0), (1.0, 0.0), (0.0, 1.0), (1.0, 1.0) })
                {
                    var h = new Rectangle
                    {
                        Width = 7, Height = 7, RadiusX = 1.5, RadiusY = 1.5,
                        Fill = Brushes.White, Stroke = accent, StrokeThickness = 1.5, IsHitTestVisible = false,
                    };
                    Canvas.SetLeft(h, b.X * z - 2 + hx * (rect.Width) - 3.5);
                    Canvas.SetTop(h, b.Y * z - 2 + hy * (rect.Height) - 3.5);
                    Overlay.Children.Add(h);
                }
            }
        }
    }

    void Canvas_BackgroundClick(object sender, MouseButtonEventArgs e)
    {
        // clicks on the grey area around the tape clear the selection (but not clicks on scrollbars)
        if (e.OriginalSource is DependencyObject d &&
            (d == Overlay || Overlay.IsAncestorOf(d) || FindParent<ScrollBar>(d) != null)) return;
        _vm.Selected = null;
    }

    void Deselect_Click(object sender, RoutedEventArgs e) => _vm.Selected = null;

    static T? FindParent<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null)
        {
            if (d is T t) return t;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    // ------------------------------------------------------------------ mouse

    Point ToDots(Point p) => new(p.X / _vm.Zoom, p.Y / _vm.Zoom);

    void Overlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        Overlay.Focus();
        var p = e.GetPosition(Overlay);
        var d = ToDots(p);
        var hit = _vm.HitTest(d.X, d.Y);
        _vm.Selected = hit;
        if (hit == null) return;

        _dragElement = hit;
        _dragStart = p;
        _dragX0 = hit.X;
        _dragY0 = hit.Y;
        Overlay.CaptureMouse();
        e.Handled = true;
    }

    void Overlay_MouseMove(object sender, MouseEventArgs e)
    {
        var p = e.GetPosition(Overlay);
        if (_dragElement == null)
        {
            var d = ToDots(p);
            Overlay.Cursor = _vm.HitTest(d.X, d.Y) != null ? Cursors.SizeAll : Cursors.Arrow;
            return;
        }
        int dx = (int)Math.Round((p.X - _dragStart.X) / _vm.Zoom);
        int dy = (int)Math.Round((p.Y - _dragStart.Y) / _vm.Zoom);
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            if (Math.Abs(dx) > Math.Abs(dy)) dy = 0; else dx = 0; // lock to one axis
        }
        _dragElement.X = Math.Max(0, _dragX0 + dx);
        _dragElement.Y = _dragY0 + dy;
    }

    void Overlay_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _dragElement = null;
        Overlay.ReleaseMouseCapture();
    }

    // ------------------------------------------------------------------ keyboard

    void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // leave keys alone while typing in a text field
        if (Keyboard.FocusedElement is TextBoxBase or ComboBox or Slider) return;
        if (_vm.Selected == null) return;

        int step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
        switch (e.Key)
        {
            case Key.Left: _vm.MoveSelected(-step, 0); break;
            case Key.Right: _vm.MoveSelected(step, 0); break;
            case Key.Up: _vm.MoveSelected(0, -step); break;
            case Key.Down: _vm.MoveSelected(0, step); break;
            case Key.Delete: _vm.DeleteCommand.Execute(null); break;
            case Key.Escape: _vm.Selected = null; break;
            default: return;
        }
        e.Handled = true;
    }
}

/// <summary>Binds a RadioButton to one enum value (ConverterParameter).</summary>
public sealed class EnumEqualsConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        Equals(value, parameter);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? parameter : Binding.DoNothing;
}

/// <summary>Dots (180 dpi) → "≈ 2.1 mm".</summary>
public sealed class DotsToMmConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is int d ? $"{d * 25.4 / 180:0.0} mm" : "";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>Visibility from null / non-null.</summary>
public sealed class NullToVisibility : IValueConverter
{
    public static readonly NullToVisibility CollapsedIfNull = new() { _visibleIfNull = false };
    public static readonly NullToVisibility VisibleIfNull = new() { _visibleIfNull = true };
    bool _visibleIfNull;

    public object Convert(object? value, Type targetType, object parameter, CultureInfo culture) =>
        (value == null) == _visibleIfNull ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
