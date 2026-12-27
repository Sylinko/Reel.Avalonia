using System.Diagnostics;
using System.Globalization;

namespace Reel.Avalonia.Experiments.Encoding;

// The same private encoder options go to the CLI and both sets of bindings.
// A zero target bitrate lets NVENC's VBR use the requested CQ.
internal sealed class NvencProfile(int cq, bool directRgba)
{
    public bool DirectRgba { get; } = directRgba;

    public (string Key, string Value)[] Options { get; } =
    [
        ("preset", "p4"), ("tune", "hq"), ("rc", "vbr"), ("cq", cq.ToString(CultureInfo.InvariantCulture))
    ];
}

// Experimental comparison only. Keep the shipping FFmpeg.Mp4 profile unchanged.
internal sealed class NvencPipe : IAsyncDisposable
{
    private readonly Process _process;
    private readonly Task<string> _errors;

    public NvencPipe(string executable, string path, int width, int height, int fps, int scaleThreads, NvencProfile profile)
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardError = true,
            ArgumentList =
            {
                "-v", "error", "-nostdin", "-n", "-f", "rawvideo", "-pixel_format", "rgba",
                "-video_size", FormattableString.Invariant($"{width}x{height}"),
                "-framerate", fps.ToString(CultureInfo.InvariantCulture), "-i", "pipe:0",
                "-c:v", "h264_nvenc", "-b:v", "0", "-color_range", "tv"
            }
        };
        var args = info.ArgumentList;
        if (profile.DirectRgba)
        {
            // Reject auto-inserted conversions. NVENC's packed RGB path produces
            // the BT.601 matrix; the color chart probe verifies it independently.
            args.Add("-pix_fmt");
            args.Add("+rgba");
            args.Add("-colorspace");
            args.Add("bt470bg");
        }
        else
        {
            args.Add("-filter_threads");
            args.Add(scaleThreads.ToString(CultureInfo.InvariantCulture));
            args.Add("-vf");
            args.Add("scale=out_color_matrix=bt709,format=yuv420p");
            args.Add("-colorspace");
            args.Add("bt709");
        }
        foreach (var (key, value) in profile.Options)
        {
            args.Add("-" + key);
            args.Add(value);
        }
        args.Add("-movflags");
        args.Add("+faststart");
        args.Add(path);
        _process = Process.Start(info) ?? throw new InvalidOperationException("Cannot launch NVENC CLI.");
        _errors = _process.StandardError.ReadToEndAsync();
    }

    public async ValueTask WriteAsync(ReadOnlyMemory<byte> pixels)
    {
        try
        {
            await _process.StandardInput.BaseStream.WriteAsync(pixels);
        }
        catch (IOException ex)
        {
            Stop();
            throw new IOException($"NVENC stopped reading frames. {await _errors}", ex);
        }
    }

    public async Task CompleteAsync()
    {
        _process.StandardInput.Close();
        await _process.WaitForExitAsync();
        if (_process.ExitCode != 0) throw new IOException($"NVENC CLI: {await _errors}");
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            Stop();
            await _process.WaitForExitAsync();
            await _errors;
        }
        finally
        {
            _process.Dispose();
        }
    }

    private void Stop()
    {
        if (!_process.HasExited) _process.Kill();
    }
}
