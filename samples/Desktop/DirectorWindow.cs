using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using ShapePath = Avalonia.Controls.Shapes.Path;

namespace Reel.Avalonia.Samples.Desktop;

// A sibling window, never an overlay in the recorded visual tree. Its time is supplied
// by the host so the director keeps wall time even during a slow-motion take.
internal sealed class DirectorWindow : Window
{
    private static readonly IBrush Ink = Paint("#F4F8FF");
    private static readonly IBrush Secondary = Paint("#AFBED0");
    private static readonly IBrush Mint = Paint("#71E8CA");
    private static readonly IBrush DividingLine = Paint("#303B4E");
    private static readonly IBrush Paper = Paint("#131B28");
    private static readonly IBrush Highlight = Paint("#203E40");
    private static readonly IBrush Recording = Paint("#FF727B");
    private static readonly IBrush Warning = Paint("#FFB673");

    private readonly CueRow[] _rows = [new(1, "打开模组商店"), new(2, "选择 Circle"), new(3, "点击安装"), new(4, "等待安装完成")];
    private readonly TextBlock _timer = Label("", 16, Ink);
    private readonly TextBlock _progress = Label("", 14, Secondary);
    private readonly TextBlock _rate = Label("", 14, Secondary);
    private readonly Border _indicator = new() { Width = 9, Height = 9, CornerRadius = new CornerRadius(5) };

    private long _tenths = -1;
    private int _step = int.MinValue;
    private double _speed;

    public DirectorWindow()
    {
        // WS_EX_NOACTIVATE also keeps focus in the target when the user grabs this panel.
        Win32Properties.AddWindowStylesCallback(this, static (style, extended) => (style, extended | 0x08000000u));
        Title = "Reel  /  导演提示";
        Width = 300;
        Height = 326;
        CanResize = false;
        ShowActivated = false;
        ShowInTaskbar = false;
        Topmost = true;
        WindowDecorations = WindowDecorations.None;
        FontFamily = new FontFamily("MiSans, Microsoft YaHei UI, sans-serif");
        Background = Paper;
        _timer.FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace");
        _rate.HorizontalAlignment = HorizontalAlignment.Right;

        var slate = DrawIcon("M2 9 L1 5 L20 1 L21 5 Z M2 9 H22 V20 Q22 22 20 22 H4 Q2 22 2 20 Z M6 4 L10 7 M13 2.5 L17 5.5", 21, 21);
        var header = new Panel
        {
            Height = 38, Margin = new Thickness(9, 0, 9, 12),
            Children =
            {
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 10,
                    Children = { slate, Label("导演提示", 18, Ink, FontWeight.SemiBold) }
                },
                new StackPanel
                {
                    HorizontalAlignment = HorizontalAlignment.Right, Orientation = Orientation.Horizontal, Spacing = 8,
                    Children = { _indicator, _timer }
                }
            }
        };
        var list = new StackPanel { Spacing = 4 };
        foreach (var row in _rows) list.Children.Add(row);
        Content = new Border
        {
            BorderThickness = new Thickness(1), BorderBrush = DividingLine, Padding = new Thickness(12),
            Child = new StackPanel
            {
                Children =
                {
                    header, list,
                    new Border { Height = 1, Background = DividingLine, Margin = new Thickness(9, 12, 9, 0) },
                    new Panel { Margin = new Thickness(9, 5, 9, 0), Height = 28, Children = { _progress, _rate } }
                }
            }
        };
        PointerPressed += (_, e) =>
        {
            if (e.Pointer.IsPrimary && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
        };
        UpdateCue(0, TimeSpan.Zero, 1);
    }

    /// <summary>
    /// Show the action (0–3), completion (4), saving (-1), accepted (-2) or review needed (-3).
    /// Only refresh the timer when another displayed tenth of a second has elapsed.
    /// </summary>
    public void UpdateCue(int step, TimeSpan wall, double speed)
    {
        var tenths = wall.Ticks / (TimeSpan.TicksPerSecond / 10);
        if (_tenths != tenths)
        {
            _tenths = tenths;
            _timer.Text = $"{tenths / 600:00}:{wall.Seconds:00}.{tenths % 10}";
        }
        if (!_speed.Equals(speed))
        {
            _speed = speed;
            _rate.Text = FormattableString.Invariant($"动画  {speed:0.##}×");
        }
        if (_step == step) return;

        _step = step;
        _indicator.Background = step switch { -3 => Warning, -2 => Mint, -1 => Secondary, _ => Recording };
        _progress.Text = step switch
        {
            -3 => "已保存 · 请复查",
            -2 => "已保存",
            -1 => "正在保存…",
            4 => "步骤完成",
            _ => $"步骤  {step + 1:00} / {_rows.Length:00}"
        };
        for (var i = 0; i < _rows.Length; i++)
        {
            _rows[i].SetState(isCurrent: step == i, isDone: step < 0 || i < step);
        }
    }

    private static ImmutableSolidColorBrush Paint(string hex) => new(Color.Parse(hex));

    private static TextBlock Label(string text, double size, IBrush ink, FontWeight weight = FontWeight.Normal) =>
        new() { Text = text, FontSize = size, FontWeight = weight, Foreground = ink, VerticalAlignment = VerticalAlignment.Center };

    private static ShapePath DrawIcon(string path, int width, int height) => new()
    {
        Data = StreamGeometry.Parse(path), Width = width, Height = height, Stretch = Stretch.Uniform,
        Stroke = Mint, StrokeThickness = 1.8, StrokeJoin = PenLineJoin.Round, StrokeLineCap = PenLineCap.Round,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };

    private sealed class CueRow : Border
    {
        private readonly Border _badge = new() { Width = 26, Height = 26, CornerRadius = new CornerRadius(13) };
        private readonly ShapePath _check = DrawIcon("M1 5 L5 9 L13 1", 14, 11);
        private readonly ShapePath _arrow = DrawIcon("M1 6 H14 M9 1 L14 6 L9 11", 16, 13);
        private readonly TextBlock _number;
        private readonly TextBlock _label;

        public CueRow(int number, string label)
        {
            Height = 48;
            CornerRadius = new CornerRadius(12);
            Padding = new Thickness(10, 0, 15, 0);
            _number = Label(number.ToString(), 14, Secondary, FontWeight.SemiBold);
            _number.HorizontalAlignment = HorizontalAlignment.Center;
            _badge.Child = new Panel { Children = { _number, _check } };
            _label = Label(label, 16, Ink);
            _arrow.HorizontalAlignment = HorizontalAlignment.Right;
            Child = new Panel
            {
                Children =
                {
                    new StackPanel { Spacing = 13, Orientation = Orientation.Horizontal, Children = { _badge, _label } },
                    _arrow
                }
            };
        }

        public void SetState(bool isCurrent, bool isDone)
        {
            Background = isCurrent ? Highlight : null;
            _badge.Background = isCurrent ? Mint : isDone ? Highlight : DividingLine;
            _number.IsVisible = !isDone;
            _number.Foreground = isCurrent ? Paper : Secondary;
            _check.IsVisible = isDone;
            _arrow.IsVisible = isCurrent;
            _label.Foreground = isCurrent ? Ink : Secondary;
            _label.FontWeight = isCurrent ? FontWeight.SemiBold : FontWeight.Normal;
        }
    }
}
