using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Media;

namespace Reel.Avalonia;

/// <summary>
/// Output factories for the external FFmpeg executable. The package does not bundle native binaries.
/// </summary>
public static class FFmpeg
{
    /// <summary>
    /// Streams one constant-rate shot to a silent H.264 MP4. Odd dimensions are padded on the
    /// right or bottom. The destination must not exist and is published only on completion.
    /// </summary>
    /// <param name="path">Destination MP4 path. Reel writes a sibling .reel.json timeline.</param>
    /// <param name="crf">libx264 constant rate factor, 0 to 51. Lower means higher quality.</param>
    /// <param name="background">Opaque color behind transparent pixels. Defaults to black.</param>
    /// <param name="executable">FFmpeg executable name or path. Requires libx264.</param>
    public static IFrameOutput Mp4(string path, int crf = 16, Color? background = null, string executable = "ffmpeg")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        ArgumentOutOfRangeException.ThrowIfNegative(crf);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(crf, 51);
        if (background is { A: not 255 })
        {
            throw new ArgumentException("The MP4 background must be opaque.", nameof(background));
        }

        var destination = Path.GetFullPath(path);
        if (!string.Equals(Path.GetExtension(destination), ".mp4", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Expected an .mp4 destination.", nameof(path));
        }
        return Path.Exists(destination)
            ? throw new IOException($"Refusing to overwrite {destination}.")
            : new Mp4Output(destination, crf, background ?? Colors.Black, executable);
    }

    private sealed class Mp4Output(string path, int crf, Color background, string executable) : IFrameOutput
    {
        public string ReportPath { get; } = Path.ChangeExtension(path, ".reel.json");

        private readonly string _temporary = Path.ChangeExtension(path, $"{Guid.NewGuid():N}.partial.mp4");
        private Process? _process;
        private Task<string>? _stderr;
        private byte[]? _opaque;
        private PixelSize _size;
        private int _fps;
        private int _next;
        private bool _isClosed;

        public async ValueTask WriteAsync(VideoFrame frame, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_isClosed, this);
            cancellationToken.ThrowIfCancellationRequested();
            if (frame.Index != _next || frame.Fps <= 0 || frame.Size.Width <= 0 || frame.Size.Height <= 0 ||
                frame.Pixels.Length != checked(frame.Size.Width * frame.Size.Height * 4))
            {
                throw new ArgumentException($"Expected RGBA8 frame {_next} at a positive frame rate.", nameof(frame));
            }

            if (_process == null)
            {
                _size = frame.Size;
                _fps = frame.Fps;
                _process = Start();
                // Drain stderr until the process exits, even if this frame's write is cancelled.
                _stderr = _process.StandardError.ReadToEndAsync(CancellationToken.None);
            }
            else if (_size != frame.Size || _fps != frame.Fps)
            {
                throw new ArgumentException("MP4 size and frame rate must stay constant.", nameof(frame));
            }

            // Killing the child also releases a blocked write on platforms where redirected
            // stdin cannot be interrupted by the cancellation token alone.
            await using var registration = cancellationToken.Register(Stop).ConfigureAwait(false);
            try
            {
                var pixels = Flatten(frame.Pixels);
                await _process.StandardInput.BaseStream.WriteAsync(pixels, cancellationToken).ConfigureAwait(false);
                _next++;
            }
            catch (IOException error)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Stop();
                var message = await ReadErrorAsync().ConfigureAwait(false);
                throw new IOException($"FFmpeg stopped accepting frame {frame.Index}. {message}", error);
            }
        }

        public async ValueTask CompleteAsync(CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_isClosed, this);
            _isClosed = true;
            cancellationToken.ThrowIfCancellationRequested();
            if (_process == null)
            {
                throw new InvalidOperationException("Cannot encode an empty video.");
            }

            await using var registration = cancellationToken.Register(Stop).ConfigureAwait(false);
            _process.StandardInput.Close();
            await _process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            var message = await ReadErrorAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (_process.ExitCode != 0 || !File.Exists(_temporary) || new FileInfo(_temporary).Length == 0)
            {
                throw new IOException($"FFmpeg failed (exit {_process.ExitCode}). {message}");
            }

            File.Move(_temporary, path);
        }

        public async ValueTask DisposeAsync()
        {
            _isClosed = true;
            if (_process == null)
            {
                return;
            }

            try
            {
                Stop();
                await _process.WaitForExitAsync().ConfigureAwait(false);
                await ReadErrorAsync().ConfigureAwait(false);
            }
            finally
            {
                _process.Dispose();
                _process = null;
                _opaque = null;
                File.Delete(_temporary);
            }
        }

        private Process Start()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var matte = $"0x{background.R:X2}{background.G:X2}{background.B:X2}";
            var info = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardError = true,
                ArgumentList =
                {
                    "-hide_banner", "-loglevel", "error", "-nostdin", "-n",
                    "-f", "rawvideo", "-pixel_format", "rgba",
                    "-video_size", FormattableString.Invariant($"{_size.Width}x{_size.Height}"),
                    "-framerate", _fps.ToString(CultureInfo.InvariantCulture), "-i", "pipe:0",
                    "-vf", $"pad=ceil(iw/2)*2:ceil(ih/2)*2:0:0:{matte},scale=out_color_matrix=bt709",
                    "-colorspace", "bt709", "-c:v", "libx264", "-pix_fmt", "yuv420p",
                    "-crf", crf.ToString(CultureInfo.InvariantCulture), "-movflags", "+faststart",
                    "-f", "mp4", _temporary
                }
            };
            try
            {
                return Process.Start(info) ?? throw new IOException($"Cannot start FFmpeg at {executable}.");
            }
            catch (Win32Exception error) when (error.NativeErrorCode is 2 or 3)
            {
                throw new FileNotFoundException("Install FFmpeg with libx264 or pass its path as the executable argument.", executable, error);
            }
        }

        private void Stop()
        {
            try
            {
                if (_process is { HasExited: false } process)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException)
            {
                // The encoder exited between checking and killing it.
            }
        }

        private async Task<string> ReadErrorAsync() => _stderr == null ? "" : (await _stderr.ConfigureAwait(false)).Trim();

        private ReadOnlyMemory<byte> Flatten(ReadOnlyMemory<byte> pixels)
        {
            // Never alter the recorder's buffer. Only allocate a scratch frame if alpha occurs.
            var source = pixels.Span;
            var first = 0;
            while (first < source.Length && source[first + 3] == 255)
            {
                first += 4;
            }
            if (first == source.Length)
            {
                return pixels;
            }

            _opaque ??= new byte[source.Length];
            source.CopyTo(_opaque);
            for (var i = first; i < source.Length; i += 4)
            {
                var alpha = source[i + 3];
                if (alpha == 255)
                {
                    continue;
                }
                _opaque[i] = Blend(source[i], background.R, alpha);
                _opaque[i + 1] = Blend(source[i + 1], background.G, alpha);
                _opaque[i + 2] = Blend(source[i + 2], background.B, alpha);
                _opaque[i + 3] = 255;
            }
            return _opaque;
        }

        private static byte Blend(byte value, byte matte, byte alpha) =>
            (byte)((value * alpha + matte * (255 - alpha) + 127) / 255);
    }
}
