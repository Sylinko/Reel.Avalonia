using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Media;

namespace Reel.Avalonia;

/// <summary>
/// Output factories for the external FFmpeg executable. The package does not bundle native binaries.
/// </summary>
public static partial class FFmpeg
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
        => Mp4(path, FFmpegEncoder.X264(crf), background, executable);

    /// <summary>
    /// Stream to an external FFmpeg process with an explicit MP4 video encoder and codec options.
    /// No encoder substitution is attempted on failure.
    /// </summary>
    public static IFrameOutput Mp4(string path, FFmpegEncoder encoder, Color? background = null, string executable = "ffmpeg")
    {
        ArgumentNullException.ThrowIfNull(encoder);
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        return new CliOutput(path, VideoSettings.Mp4(path, encoder, background), executable, null);
    }

    /// <summary>
    /// Configure a single local video file. The callback runs once before recording starts.
    /// </summary>
    public static IFrameOutput Video(string path, Action<CliVideoOptions> configure, string executable = "ffmpeg")
    {
        ArgumentNullException.ThrowIfNull(configure);
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        var options = new CliVideoOptions();
        configure(options);
        return new CliOutput(path, new VideoSettings(path, options), executable, options.Filter);
    }

    private sealed class CliOutput(string path, VideoSettings settings, string executable, string? filter)
        : VideoFileOutput(path, settings.PreserveAlpha ? null : settings.Background, settings.PadToEven)
    {
        private Process? _process;
        private Task<string>? _stderr;
        private Task<int>? _filteredCount;

        protected override async ValueTask WriteFrameAsync(ReadOnlyMemory<byte> pixels, int index, CancellationToken token)
        {
            if (_process == null)
            {
                await CodecOptions.ValidateCliAsync(executable, settings.Encoder.Options, "encoder", settings.Encoder.Name, token)
                    .ConfigureAwait(false);
                await CodecOptions.ValidateCliAsync(executable, settings.MuxerOptions, "muxer", settings.Container, token)
                    .ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                _process = Start();
                if (filter != null) _filteredCount = ReadCountAsync(_process.StandardOutput);
                // Drain stderr until the process exits, even if this frame's write is cancelled.
                _stderr = _process.StandardError.ReadToEndAsync(CancellationToken.None);
            }

            // Killing the child also releases a blocked write on platforms where redirected
            // stdin cannot be interrupted by the cancellation token alone.
            await using var registration = token.Register(Stop).ConfigureAwait(false);
            try
            {
                await _process.StandardInput.BaseStream.WriteAsync(pixels, token).ConfigureAwait(false);
            }
            catch (IOException error)
            {
                token.ThrowIfCancellationRequested();
                Stop();
                var message = await ReadErrorAsync().ConfigureAwait(false);
                throw new IOException($"FFmpeg ({settings.Encoder.Name}) stopped accepting frame {index}. {message}", error);
            }
        }

        protected override async ValueTask FinishAsync(CancellationToken token)
        {
            var process = _process ?? throw new InvalidOperationException("Missing FFmpeg process.");
            await using var registration = token.Register(Stop).ConfigureAwait(false);
            process.StandardInput.Close();
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            var message = await ReadErrorAsync().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0)
            {
                throw new IOException($"FFmpeg ({settings.Encoder.Name}) failed (exit {process.ExitCode}). {message}");
            }
            CodecOptions.ThrowIfIgnored(message);
            if (_filteredCount != null && await _filteredCount.ConfigureAwait(false) != FrameCount)
            {
                throw new IOException($"The filter must preserve all {FrameCount} output frames.");
            }
        }

        protected override async ValueTask CloseAsync()
        {
            if (_process == null) return;
            try
            {
                Stop();
                await _process.WaitForExitAsync().ConfigureAwait(false);
                await ReadErrorAsync().ConfigureAwait(false);
                if (_filteredCount != null) await _filteredCount.ConfigureAwait(false);
            }
            finally
            {
                _process.Dispose();
                _process = null;
            }
        }

        private Process Start()
        {
            var info = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardError = true,
                RedirectStandardOutput = filter != null,
                ArgumentList =
                {
                    "-hide_banner", "-loglevel", "warning", "-nostdin", "-n",
                    "-f", "rawvideo", "-pixel_format", "rgba",
                    "-video_size", FormattableString.Invariant($"{CodedSize.Width}x{CodedSize.Height}"),
                    "-framerate", Fps.ToString(CultureInfo.InvariantCulture), "-i", "pipe:0",
                    "-c:v", settings.Encoder.Name, "-color_range", settings.FullRange ? "pc" : "tv"
                }
            };
            var args = info.ArgumentList;
            var filters = new List<string>();
            if (filter != null)
            {
                // A custom chain cannot silently change the source size or output clock.
                args.Add("-progress");
                args.Add("pipe:1");
                var w = CodedSize.Width;
                var h = CodedSize.Height;
                filters.Add(filter);
                filters.Add("format=rgba");
                filters.Add(FormattableString.Invariant($"crop='if(eq(iw,{w})*eq(ih,{h}),iw,0)':ih:0:0"));
                filters.Add(FormattableString.Invariant($"settb=1/{Fps},setpts=N"));
            }
            if (settings.PixelFormat != "rgba")
            {
                var matrix = settings.Matrix == "bt470bg" ? "bt601" : "bt709";
                filters.Add($"scale=out_color_matrix={matrix}:out_range={(settings.FullRange ? "pc" : "tv")}");
                filters.Add("format=" + settings.PixelFormat);
            }
            if (filters.Count > 0)
            {
                args.Add("-vf");
                args.Add(string.Join(',', filters));
            }
            args.Add("-colorspace");
            args.Add(settings.Matrix);
            args.Add("-pix_fmt");
            // A '+' disables implicit pixel conversions. Allow format negotiation *inside*
            // a caller filter chain, but reject a substituted output format before publish.
            args.Add(filter == null ? "+" + settings.PixelFormat : settings.PixelFormat);
            CodecOptions.AppendCli(args, settings.Encoder.Options);
            foreach (var (key, value) in settings.MuxerOptions)
            {
                args.Add("-" + key);
                args.Add(value);
            }
            args.Add("-f");
            args.Add(settings.Container);
            args.Add(Temporary);
            try
            {
                return Process.Start(info) ?? throw new IOException($"Cannot start FFmpeg at {executable}.");
            }
            catch (Win32Exception error) when (error.NativeErrorCode is 2 or 3)
            {
                throw new FileNotFoundException("Install FFmpeg or pass its path as the executable argument.", executable, error);
            }
        }

        private static async Task<int> ReadCountAsync(StreamReader reader)
        {
            var frames = -1;
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (line.StartsWith("frame=", StringComparison.Ordinal) && int.TryParse(line.AsSpan(6), out var count))
                {
                    frames = count;
                }
            }
            return frames;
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
    }
}
