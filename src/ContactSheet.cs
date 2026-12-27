using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Platform;

namespace Reel.Avalonia;

// Both file outputs render the same review after the shot. One source image and one
// sheet are sufficient; no thumbnails or references to the recording queue survive.
internal sealed class ContactSheet : IDisposable
{
    private const int Margin = 26;
    private const int Gap = 18;
    private const int Width = 456;
    private const int CaptionHeight = 56;
    private const int TrackHeight = 30;

    private static readonly ImmutableSolidColorBrush Paper = Brush("#141921");
    private static readonly ImmutableSolidColorBrush Track = Brush("#343E4D");
    private static readonly ImmutableSolidColorBrush Ink = Brush("#F2F6FC");
    private static readonly ImmutableSolidColorBrush Muted = Brush("#ABB9CD");
    private static readonly ImmutableSolidColorBrush Accent = Brush("#65DAC2");
    private static readonly ImmutableSolidColorBrush Warning = Brush("#FFB673");

    private readonly ReviewPlan _take;
    private readonly string _path;
    private readonly RenderTargetBitmap _canvas;
    private readonly int _columns;
    private readonly int _height;
    private readonly int _top;
    private int _count;

    public ContactSheet(ReviewPlan take, string path)
    {
        if (Path.Exists(path))
        {
            throw new IOException($"Refusing to overwrite the contact sheet: {path}");
        }

        _take = take;
        _path = path;
        var count = take.Review.KeyFrames.Count;
        _columns = count switch { 1 => 1, 2 or 4 => 2, _ => 3 };
        var rows = (count + _columns - 1) / _columns;
        _height = Math.Clamp((int)Math.Round(Width * (double)take.Height / take.Width), 144, 488);
        _top = HeaderHeight + Math.Min(4, take.Regions.Count) * TrackHeight + Gap;
        _canvas = new RenderTargetBitmap(new PixelSize(
            Margin * 2 + _columns * (Width + Gap) - Gap, _top + rows * (_height + CaptionHeight)));
    }

    private int HeaderHeight => _columns == 1 ? 84 : 60;

    // Called serially on the decoder's worker. Copy directly into an Avalonia bitmap
    // while the borrowed RGBA buffer is pinned, before the next decoded frame reuses it.
    public void DrawVideoFrame(ReadOnlyMemory<byte> rgba)
    {
        var size = new PixelSize(_take.Width, _take.Height);
        if (rgba.Length != checked(size.Width * size.Height * 4))
        {
            throw new InvalidDataException("Expected a complete packed RGBA8 frame.");
        }
        fixed (byte* data = rgba.Span)
        {
            using var image = new Bitmap(PixelFormat.Rgba8888, AlphaFormat.Unpremul, (IntPtr)data, size, new Vector(96, 96), size.Width * 4);
            Draw(image);
        }
    }

    public void Draw(Bitmap image)
    {
        if (image.PixelSize != new PixelSize(_take.Width, _take.Height))
        {
            throw new InvalidDataException("The selected image does not match the take dimensions.");
        }

        var tile = Tile(_count);
        var scale = Math.Min(tile.Width / _take.Width, tile.Height / _take.Height);
        var w = scale * _take.Width;
        var h = scale * _take.Height;
        var target = new Rect(tile.Center.X - w / 2, tile.Center.Y - h / 2, w, h);
        using var context = _canvas.CreateDrawingContext(clear: _count == 0);
        if (_count == 0)
        {
            context.FillRectangle(Paper, new Rect(_canvas.Size));
        }
        context.FillRectangle(Track, tile);
        using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
        {
            context.DrawImage(image, target);
        }

        var frame = _take.Review.KeyFrames[_count++];
        if (frame.Region is not { } name) return;

        var region = _take.Regions.First(r => r.Name == name);
        var bounds = new Rect(target.X + scale * region.X, target.Y + scale * region.Y,
            scale * region.Width, scale * region.Height);
        var color = HasFinding(name) ? Warning : Accent;
        context.DrawRectangle(new ImmutablePen(color, 2), bounds.Inflate(2), 4);
    }

    public string Save()
    {
        if (_count != _take.Review.KeyFrames.Count)
        {
            throw new InvalidDataException("The contact sheet is missing one or more selected frames.");
        }

        using (var context = _canvas.CreateDrawingContext(clear: false))
        {
            Header(context);
            for (var i = 0; i < _count; i++)
            {
                var tile = Tile(i);
                var frame = _take.Review.KeyFrames[i];
                var y = tile.Bottom + 9;
                var label = frame.Region == null ? frame.Caption : $"{frame.Region}  /  {frame.Caption}";
                var color = frame.Region != null && HasFinding(frame.Region) ? Warning : Ink;
                Text(context, $"#{frame.Index}", tile.X, y, 86, 16, color, true);
                Text(context, label, tile.X + 86, y, Width - 166, 15, color);
                Text(context, $"{(double)frame.Index / _take.Fps:F3} s", tile.Right - 80, y, 80, 15, Muted, right: true);
            }
        }

        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var staging = $"{_path}.{Guid.NewGuid():N}.partial";
        try
        {
            using (var file = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                _canvas.Save(file);
            }
            File.Move(staging, _path);
            return _path;
        }
        finally
        {
            File.Delete(staging);
        }
    }

    public void Dispose() => _canvas.Dispose();

    private Rect Tile(int i)
    {
        var (row, column) = Math.DivRem(i, _columns);
        return new Rect(Margin + column * (Width + Gap), _top + row * (_height + CaptionHeight), Width, _height);
    }

    private bool HasFinding(string name) => _take.Review.Findings.Any(f => f.Region == name);

    private void Header(DrawingContext context)
    {
        var right = _canvas.Size.Width - Margin;
        var (title, color) = _take.Review.Status switch
        {
            ReviewStatus.Passed => ("Motion checks passed", Accent),
            ReviewStatus.NeedsReview => ($"Needs review  /  {_take.Review.Findings.Count}", Warning),
            _ => ("Shot overview", Muted)
        };
        context.DrawEllipse(color, null, new Point(Margin + 6, 33), 6, 6);
        Text(context, title, Margin + 23, 16, 386, 24, Ink, true);
        var info = $"{_take.Width} × {_take.Height}     /     {_take.Fps} fps     /     {_take.FrameCount} frames     /     {_take.Duration.TotalSeconds:F2} s";
        Text(context, info, right - Width, _columns == 1 ? 51 : 22, Width, 16, Muted, right: _columns != 1);

        // Align every track to the full output grid, not its individual watch span.
        var y = HeaderHeight;
        foreach (var region in _take.Regions.OrderByDescending(r => HasFinding(r.Name)).Take(4))
        {
            var issue = _take.Review.Findings.FirstOrDefault(f => f.Region == region.Name);
            var tone = issue.Region != null ? Warning : Accent;
            var summary = issue.Region == null
                ? region.LastChangedFrame is { } last ? $"Last change #{last}   /   Tail {region.TailFrames}f" : "No change"
                : issue.Kind switch
                {
                    FindingKind.MissingMotion => "Expected motion, none seen",
                    FindingKind.ShortTail => $"Tail {issue.ObservedFrames}f   /   Need {issue.LimitFrames}f",
                    _ => $"Pause {issue.ObservedFrames}f   /   Limit {issue.LimitFrames}f"
                };

            Text(context, region.Name, Margin, y, 202, 15, Ink, true);
            Text(context, summary, right - 250, y, 250, 15, tone, right: true);
            if (_columns > 1)
            {
                const int x = Margin + 220;
                var width = right - x - 270;
                var unit = width / _take.FrameCount;
                context.FillRectangle(Track, new Rect(x, y + 10, width, 2));
                context.FillRectangle(Track, new Rect(x + unit * region.StartFrame, y + 6,
                    Math.Max(1, unit * (region.EndFrame - region.StartFrame)), 10));
                foreach (var index in region.ChangedFrames)
                {
                    context.FillRectangle(tone, new Rect(x + unit * index, y + 6, Math.Max(1, unit), 10));
                }
            }
            y += TrackHeight;
        }
    }

    private static void Text(
        DrawingContext context, string text, double x, double y, double width, int size,
        IBrush color, bool bold = false, bool right = false)
    {
        var face = new Typeface(FontFamily.Default, weight: bold ? FontWeight.SemiBold : FontWeight.Normal);
        var line = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, color)
        {
            MaxTextWidth = width,
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis,
            TextAlignment = right ? TextAlignment.Right : TextAlignment.Left
        };
        context.DrawText(line, new Point(x, y));
    }

    private static ImmutableSolidColorBrush Brush(string hex) => new(Color.Parse(hex));
}
