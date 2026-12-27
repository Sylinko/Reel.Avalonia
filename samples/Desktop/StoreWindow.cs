using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace Reel.Avalonia.Samples.Desktop;

// An offline fixture, not an installer. Both the person and the rehearsal go through Button.OnClick.
internal sealed class StoreWindow : Window
{
    public event Action<int>? CueChanged;

    public int Step { get; private set; }
    public double AnimationProgress => _fill.Bounds.Width / Track.Bounds.Width;
    public Task Installation { get; private set; } = Task.CompletedTask;
    public Border Track { get; } = new() { Height = 9, Background = Paint("#DDE9E8"), CornerRadius = new CornerRadius(5) };

    private readonly TextBlock _title = Label("我的模组", 31, "#152937", FontWeight.SemiBold);
    private readonly TextBlock _detail = Label("从商店选一个模组，试试新的桌面操作。", 16, "#5C6E7A");
    private readonly TextBlock _rowTitle = Label("还没有安装模组", 21, "#152937", FontWeight.SemiBold);
    private readonly TextBlock _rowDetail = Label("已安装的模组会出现在这里", 15, "#647483");
    private readonly Border _fill = new()
    {
        Background = Paint("#00A58E"), CornerRadius = new CornerRadius(5), Width = 0, HorizontalAlignment = HorizontalAlignment.Left
    };
    private readonly ActionButton _primary = new("#096F66", "#FFFFFF") { Content = "打开模组商店", MinWidth = 150, Height = 48 };
    private readonly ActionButton _item = new("#FFFFFF", "#172A3C") { Height = 112, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _select = Label("", 16, "#096F66", FontWeight.SemiBold);
    private readonly double _speed;

    public StoreWindow(double speed)
    {
        _speed = speed;
        Width = 680;
        Height = 412;
        Title = "Reel  /  Desktop";
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("MiSans, Microsoft YaHei UI, sans-serif");
        Background = Paint("#F4F7F8");
        Track.Child = _fill;

        var glyph = new Panel { Width = 64, Height = 64, VerticalAlignment = VerticalAlignment.Center };
        glyph.Children.Add(new Border { Background = Paint("#DAF5ED"), CornerRadius = new CornerRadius(18) });
        glyph.Children.Add(new Border
        {
            Width = 34, Height = 34, CornerRadius = new CornerRadius(17),
            BorderBrush = Paint("#08796D"), BorderThickness = new Thickness(4)
        });
        glyph.Children.Add(new Border
        {
            Width = 13, Height = 13, CornerRadius = new CornerRadius(8), Background = Paint("#FFA85A"),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(12)
        });
        _select.HorizontalAlignment = HorizontalAlignment.Right;
        _select.VerticalAlignment = VerticalAlignment.Center;
        _item.Content = new Panel
        {
            Margin = new Thickness(22, 0),
            Children =
            {
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Spacing = 18,
                    Children = { glyph, new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Children = { _rowTitle, _rowDetail } } }
                },
                _select
            }
        };
        _primary.HorizontalAlignment = HorizontalAlignment.Right;
        _primary.Click += (_, _) =>
        {
            switch (Step)
            {
                case 0: GoTo(1); break;
                case 2: Installation = InstallAsync(); break;
            }
        };
        _item.Click += (_, _) => { if (Step == 1) GoTo(2); };
        var badge = Label("本地演示", 14, "#617480");
        badge.HorizontalAlignment = HorizontalAlignment.Right;
        Content = new StackPanel
        {
            Margin = new Thickness(36, 26), Spacing = 20,
            Children =
            {
                new Panel { Children = { Label("REEL   /   WORKSPACE", 14, "#096F66", FontWeight.Bold), badge } },
                new StackPanel { Spacing = 4, Children = { _title, _detail } },
                _item,
                Track,
                _primary
            }
        };
        GoTo(0);
    }

    public void Rehearse()
    {
        switch (Step)
        {
            case 1: _item.ActivateCue(); break;
            case 0 or 2: _primary.ActivateCue(); break;
        }
    }

    private async Task InstallAsync()
    {
        GoTo(3);
        var width = Track.Bounds.Width;
        var animation = new Animation
        {
            Duration = TimeSpan.FromSeconds(1.2),
            SpeedRatio = _speed,
            FillMode = FillMode.Forward,
            Children =
            {
                new KeyFrame { Cue = new Cue(0), Setters = { new Setter(WidthProperty, 0d) } },
                new KeyFrame { Cue = new Cue(1), Setters = { new Setter(WidthProperty, width) } }
            }
        };
        await animation.RunAsync(_fill);
        _fill.Width = width;
        GoTo(4);
    }

    private void GoTo(int step)
    {
        Step = step;
        _item.IsEnabled = step == 1;
        _primary.IsVisible = step != 1;
        _primary.IsEnabled = step is 0 or 2;
        Track.Opacity = step >= 2 ? 1 : 0;
        if (step > 0)
        {
            _title.Text = "模组商店";
            _detail.Text = step switch
            {
                1 => "选择一个模组，查看它能做什么。",
                2 => "圈选屏幕上的内容，直接向助手提问。",
                3 => "正在安装 Circle…",
                _ => "安装完成，可以开始圈选了。"
            };
            _rowTitle.Text = "Circle";
            _rowDetail.Text = "圈选提问    /    桌面工具";
            _select.Text = step switch { 1 => "查看详情   →", 4 => "已安装", _ => "已选择" };
            _primary.Content = step switch { 2 => "安装", 3 => "安装中…", _ => "安装完成" };
        }
        CueChanged?.Invoke(step);
    }

    private static TextBlock Label(string text, double size, string hex, FontWeight weight = FontWeight.Normal) =>
        new() { Text = text, FontSize = size, Foreground = Paint(hex), FontWeight = weight };

    private static SolidColorBrush Paint(string hex) => new(Color.Parse(hex));

    private sealed class ActionButton : Button
    {
        public ActionButton(string background, string foreground)
        {
            Cursor = new global::Avalonia.Input.Cursor(global::Avalonia.Input.StandardCursorType.Hand);
            Template = new FuncControlTemplate<Button>((button, _) =>
            {
                var card = new Border
                {
                    Background = Paint(background),
                    CornerRadius = new CornerRadius(16),
                    BorderThickness = new Thickness(2),
                    Child = new global::Avalonia.Controls.Presenters.ContentPresenter
                    {
                        [!ContentProperty] = button[!ContentProperty],
                        Foreground = Paint(foreground), FontSize = 16, FontWeight = FontWeight.SemiBold,
                        HorizontalContentAlignment = button.Content is Control ? HorizontalAlignment.Stretch : HorizontalAlignment.Center,
                        VerticalContentAlignment = VerticalAlignment.Center
                    }
                };
                button.PointerEntered += (_, _) => card.BorderBrush = Paint("#53C5AC");
                button.PointerExited += (_, _) => card.BorderBrush = null;
                return card;
            });
        }

        public void ActivateCue() => OnClick();
    }
}
