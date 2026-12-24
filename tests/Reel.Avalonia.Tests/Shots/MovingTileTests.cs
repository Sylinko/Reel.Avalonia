using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Reel.Avalonia.Tests.Shots;

/// <summary>
/// Establishes a two-frame reference shot using Avalonia's own headless capture API.
/// </summary>
public sealed class MovingTileTests
{
    [AvaloniaTest]
    public void CaptureRenderedFrame_WhenTileMoves_PreservesBothPositions()
    {
        var tile = new Border
        {
            Width = 32,
            Background = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        var window = new Window
        {
            Width = 64,
            Height = 32,
            WindowDecorations = WindowDecorations.None,
            Background = Brushes.Black,
            Content = tile
        };

        window.Show();
        try
        {
            using var before = window.CaptureRenderedFrame();
            tile.HorizontalAlignment = HorizontalAlignment.Right;
            using var after = window.CaptureRenderedFrame();

            // Read both only after the second draw: a reused buffer must not overwrite the first frame.
            AssertHalves(before, 255, 0);
            AssertHalves(after, 0, 255);
        }
        finally
        {
            window.Close();
        }
    }

    private static void AssertHalves(WriteableBitmap? frame, byte left, byte right)
    {
        Assert.That(frame, Is.Not.Null);
        Assert.That(frame.PixelSize, Is.EqualTo(new PixelSize(64, 32)));
        using var pixels = frame.Lock();
        Assert.That(pixels.Format.BitsPerPixel, Is.EqualTo(32));

        // The green channel is at byte 1 in both RGBA and BGRA.
        var row = pixels.Address + 16 * pixels.RowBytes;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Marshal.ReadByte(row, 16 * 4 + 1), Is.EqualTo(left));
            Assert.That(Marshal.ReadByte(row, 48 * 4 + 1), Is.EqualTo(right));
        }
    }
}
