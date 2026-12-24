using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using Reel.Avalonia.Capture;

namespace Reel.Avalonia.Experiments.Composition;

internal readonly record struct TwoRowSample(TimeSpan Time, long Timestamp, int Width, int Offset);

internal sealed class TwoRowShot : IDisposable
{
    public Border Top { get; } = CreateTile(VerticalAlignment.Top);
    public Border Bottom { get; } = CreateTile(VerticalAlignment.Bottom);
    public TwoRowSample Latest { get; private set; }

    private readonly Window _window = new() { Width = 80, Height = 32, WindowDecorations = WindowDecorations.None };
    private readonly HeadlessFrameSource _source;
    private readonly byte[] _pixels = new byte[80 * 32 * 4];

    public TwoRowShot()
    {
        _window.Content = new Grid { Background = Brushes.Black, Children = { Top, Bottom } };
        _source = new HeadlessFrameSource(_window, Capture);
    }

    public Compositor Show()
    {
        _window.Show();
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var visual = ElementComposition.GetElementVisual(Top);
        Assert.That(visual, Is.Not.Null);
        return visual.Compositor;
    }

    public TimeSpan Pulse()
    {
        TimeSpan? observed = null;
        _window.RequestAnimationFrame(now => observed = now);
        // A pending batch can defer the pulse until its completion reaches the UI thread.
        // Pump the same request; scheduling another one would invalidate the measurement.
        for (var i = 0; i < 4 && !observed.HasValue; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }

        return observed ?? throw new TimeoutException("The UI clock never dispatched the requested animation frame.");
    }

    public byte[] CopyPixels() => [.. _pixels];

    public void Dispose()
    {
        _window.Close();
        _source.Dispose();
    }

    private static Border CreateTile(VerticalAlignment alignment)
    {
        return new Border
        {
            Background = Brushes.White,
            Width = 8,
            Height = 16,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = alignment
        };
    }

    private void Capture(RenderedFrame frame)
    {
        if (frame.Size.Width != 80 || frame.Size.Height != 32 || frame.Format.BitsPerPixel != 32)
        {
            throw new InvalidOperationException("Expected an 80x32, 32-bit framebuffer.");
        }
        const int Stride = 80 * 4;
        for (var y = 0; y < frame.Size.Height; y++)
        {
            frame.Pixels.Slice(y * frame.RowBytes, Stride).CopyTo(_pixels.AsSpan(y * Stride));
        }

        var width = 0;
        var offset = -1;
        for (var x = 0; x < frame.Size.Width; x++)
        {
            if (frame.Pixels[8 * frame.RowBytes + 4 * x + 1] >= 128)
            {
                width++;
            }

            if (offset < 0 && frame.Pixels[24 * frame.RowBytes + 4 * x + 1] >= 128)
            {
                offset = x;
            }
        }

        Latest = new TwoRowSample(frame.CompositionTime, frame.CaptureTimestamp, width, offset);
    }
}
