using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Avalonia;

namespace Reel.Avalonia;

internal static class ReviewDecoder
{
    public static int[] SelectIndices(
        string path, IReadOnlyList<int> indices, Action<ReviewImage> consume, ReviewPlan? plan, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(indices);
        ArgumentNullException.ThrowIfNull(consume);
        token.ThrowIfCancellationRequested();
        // Caller-owned lists may change while either decoder is running.
        var selected = indices.ToArray();
        if (selected.Length == 0) throw new ArgumentException("Request at least one frame.", nameof(indices));
        var previous = -1;
        foreach (var index in selected)
        {
            if (index <= previous || (plan != null && index >= plan.FrameCount))
            {
                throw new ArgumentException("Use distinct, ascending indices within the recording.", nameof(indices));
            }
            previous = index;
        }
        return selected;
    }

    public static PixelSize OutputSize(PixelSize coded, PixelSize? expected)
    {
        if (coded.Width <= 0 || coded.Height <= 0 || (long)coded.Width * coded.Height > Array.MaxLength / 4)
        {
            throw new IOException($"Invalid decoded dimensions: {coded}.");
        }
        if (expected is not { } size) return coded;
        // Allow exactly the source pixels, or an even coded dimension for an odd source.
        if (coded.Width < size.Width || coded.Width > size.Width + size.Width % 2 ||
            coded.Height < size.Height || coded.Height > size.Height + size.Height % 2)
        {
            throw new IOException($"Expected {size} video with optional even padding, got {coded}.");
        }
        return size;
    }

    public static async Task ReadImagesAsync(
        string videoPath,
        string executable,
        PixelSize? sourceSize,
        IReadOnlyList<int> indices,
        Action<ReviewImage> consume,
        CancellationToken cancellationToken,
        FFmpegDecoder? decoder)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (decoder != null)
        {
            decoder.CheckCli();
            await CodecOptions.ValidateCliAsync(executable, decoder.Options, "decoder", decoder.Name, cancellationToken)
                .ConfigureAwait(false);
        }
        // Bound the filter expression even for a request with thousands of indices.
        // For long lists decode up to the last requested frame and select in the reader.
        var useFilter = indices.Count <= 256;
        using var process = Start(videoPath, executable, indices, useFilter, decoder);
        var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
        // Disposing the registration awaits any active Stop callback before the process is disposed.
        // ReSharper disable once AccessToDisposedClosure
        await using var registration = cancellationToken.Register(() => Stop(process)).ConfigureAwait(false);

        var count = 0;
        string message;
        try
        {
            using var stream = new BufferedStream(process.StandardOutput.BaseStream);
            var header = new byte[128];
            byte[] pixels = [];
            for (var number = 0; count < indices.Count; number++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var dimensions = await ReadHeaderAsync(stream, header, cancellationToken).ConfigureAwait(false);
                if (dimensions is not { } coded) break;
                var size = OutputSize(coded, sourceSize);
                var length = checked(coded.Width * coded.Height * 4);
                if (pixels.Length != length) pixels = GC.AllocateUninitializedArray<byte>(length);
                var read = await stream.ReadAtLeastAsync(pixels, length, false, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (read != length) break;
                if (!useFilter && number != indices[count]) continue;

                // Crop after conversion to avoid subsampled YUV rounding odd dimensions down.
                var stride = size.Width * 4;
                if (size.Width != coded.Width)
                {
                    for (var row = 1; row < size.Height; row++)
                    {
                        Buffer.BlockCopy(pixels, row * coded.Width * 4, pixels, row * stride, stride);
                    }
                }
                consume(new ReviewImage(indices[count++], size, pixels.AsMemory(0, stride * size.Height)));
            }
        }
        catch
        {
            // A failed consumer leaves no reader to unblock a full output pipe.
            Stop(process);
            throw;
        }
        finally
        {
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            message = (await stderr.ConfigureAwait(false)).Trim();
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (process.ExitCode != 0)
        {
            throw new IOException($"FFmpeg failed to decode review frames (exit {process.ExitCode}). {message}");
        }
        CodecOptions.ThrowIfIgnored(message);
        if (count != indices.Count)
        {
            throw new IOException($"Missing or incomplete frame {indices[count]} in {videoPath}.");
        }
    }

    // FFmpeg's PAM output is a small ASCII header followed by raw RGBA. This gets the
    // actual decoded dimensions in a single pass, without ffprobe or guessing frame sizes.
    private static async ValueTask<PixelSize?> ReadHeaderAsync(Stream stream, byte[] header, CancellationToken token)
    {
        for (var n = 0; n < header.Length; n++)
        {
            if (await stream.ReadAsync(header.AsMemory(n, 1), token).ConfigureAwait(false) == 0) return null;
            if (n < 6 || header[n] != '\n' || !header.AsSpan(n - 6, 7).SequenceEqual("ENDHDR\n"u8)) continue;
            var lines = Encoding.ASCII.GetString(header, 0, n + 1).Split('\n');
            if (lines is ["P7", var width, var height, "DEPTH 4", "MAXVAL 255", "TUPLTYPE RGB_ALPHA", "ENDHDR", ""] &&
                width.StartsWith("WIDTH ", StringComparison.Ordinal) && height.StartsWith("HEIGHT ", StringComparison.Ordinal) &&
                int.TryParse(width.AsSpan(6), NumberStyles.None, CultureInfo.InvariantCulture, out var w) &&
                int.TryParse(height.AsSpan(7), NumberStyles.None, CultureInfo.InvariantCulture, out var h))
            {
                return new PixelSize(w, h);
            }
            break;
        }
        throw new IOException("Expected an 8-bit RGBA PAM frame from FFmpeg.");
    }

    private static Process Start(
        string path, string executable, IReadOnlyList<int> indices, bool useFilter, FFmpegDecoder? decoder)
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList =
            {
                "-hide_banner", "-loglevel", "warning", "-nostdin", "-xerror", "-protocol_whitelist", "file", "-noautorotate"
            }
        };
        // Decoder options must precede -i. The output always remains packed RGBA.
        var args = info.ArgumentList;
        if (decoder != null)
        {
            if (decoder.Name != null)
            {
                args.Add("-c:v");
                args.Add(decoder.Name);
            }
            CodecOptions.AppendCli(args, decoder.Options);
        }
        args.Add("-i");
        args.Add(Path.GetFullPath(path));
        args.Add("-map");
        args.Add("0:v:0");
        if (useFilter)
        {
            var select = string.Join("+", indices.Select(i => $"eq(n,{i.ToString(CultureInfo.InvariantCulture)})"));
            args.Add("-vf");
            args.Add($"select='{select}'");
        }
        var count = useFilter ? indices.Count : (long)indices[^1] + 1;
        string[] output =
        [
            "-fps_mode", "passthrough", "-frames:v", count.ToString(CultureInfo.InvariantCulture),
            "-c:v", "pam", "-pix_fmt", "rgba", "-f", "image2pipe", "pipe:1"
        ];
        foreach (var arg in output) args.Add(arg);
        try
        {
            return Process.Start(info) ?? throw new IOException($"Cannot start FFmpeg at {executable}.");
        }
        catch (Win32Exception error) when (error.NativeErrorCode is 2 or 3)
        {
            throw new FileNotFoundException("Install FFmpeg or pass its path as the executable argument.", executable, error);
        }
    }

    private static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill();
        }
        catch (InvalidOperationException)
        {
            // The decoder exited before Kill.
        }
    }
}
