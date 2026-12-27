using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Avalonia;

namespace Reel.Avalonia.Experiments.Encoding;

internal interface INativeEncoder : IDisposable
{
    void Write(byte[] rgba, int index);
    void Complete();
}

// Standalone Windows experiment. The shipping CLI sink is the control, not a reimplementation.
internal static class Program
{
    private const int Fps = 60;
    private static readonly string[] CpuCases = ["autogen", "sdcb", "cli-shared", "cli-path"];
    private static readonly string[] GpuCases =
        ["autogen", "cli-shared", "sdcb-nv", "cli-rgba", "autogen-nv", "sdcb-rgba", "cli-nv", "autogen-rgba"];

    public static async Task Main(string[] args)
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess || args.Length is < 6 or > 8)
            throw new ArgumentException("Windows x64: <source.mp4> <shared-ffmpeg.exe> <new-directory> <width> <frames> <rounds> [scale-threads] [nvenc-cq]");

        var source = Path.GetFullPath(args[0]);
        var shared = Path.GetFullPath(args[1]);
        var folder = Path.GetFullPath(args[2]);
        var width = int.Parse(args[3], CultureInfo.InvariantCulture);
        var count = int.Parse(args[4], CultureInfo.InvariantCulture);
        var rounds = int.Parse(args[5], CultureInfo.InvariantCulture);
        var scaleThreads = args.Length >= 7 ? int.Parse(args[6], CultureInfo.InvariantCulture) : 0;
        int? cq = args.Length == 8 ? int.Parse(args[7], CultureInfo.InvariantCulture) : null;
        if (cq is < 1 or > 51 || (cq.HasValue && scaleThreads == 0))
            throw new ArgumentException("NVENC requires CQ 1–51 and at least one scaler thread for the YUV control.");
        if (scaleThreads is < 0 or > 32) throw new ArgumentOutOfRangeException(nameof(args), "Use 0–32 scaler threads.");
        if (width is not (1920 or 3840) || count is < 4 or > 300 || rounds is < 1 or > 20)
            throw new ArgumentException("Use width 1920 or 3840, 4–300 frames, 1–20 rounds.");
        if (!File.Exists(source) || !File.Exists(shared) || Path.Exists(folder))
            throw new IOException("Use an existing recording, the shared CLI and a fresh output directory.");
        Directory.CreateDirectory(folder);
        var size = new PixelSize(width, width * 9 / 16);
        var frames = ReadFrames(source, size, count);
        using var meter = new ProcessMeter();
        using var gpu = cq.HasValue ? new GpuMeter() : null;
        var cases = cq.HasValue ? GpuCases : CpuCases;
        var results = new List<object>();
        Console.WriteLine($"{size} / {count} frames / {Fps} fps. Reported rates include open, flush and close.");

        // One untimed rehearsal per backend. Vary each backend's slot across successive rounds.
        // A fresh CLI child is still started for each measured take, as in the actual recorder.
        for (var round = 0; round <= rounds; round++)
        {
            for (var slot = 0; slot < cases.Length; slot++)
            {
                var backend = cases[(slot + round * (cq.HasValue ? 3 : 1)) % cases.Length];
                var nvenc = cq is { } quality && backend is not ("cli-shared" or "autogen")
                    ? new NvencProfile(quality, backend.EndsWith("-rgba", StringComparison.Ordinal))
                    : null;
                var path = Path.Combine(folder, $"{backend}-{round}.mp4");
                var n = round == 0 ? Math.Min(20, count) : count;
                var times = new double[n];
                var baseline = gpu?.ReadUsedMiB() ?? 0;
                var peak = baseline;
                var cpu = meter.ReadCpuTicks();
                var allocated = GC.GetTotalAllocatedBytes(true);
                var start = Stopwatch.GetTimestamp();
                var last = start;

                if (backend is "cli-nv" or "cli-rgba")
                {
                    await using var pipe = new NvencPipe(shared, path, width, size.Height, Fps, scaleThreads,
                        nvenc ?? throw new InvalidOperationException("NVENC profile required."));
                    for (var i = 0; i < n; i++)
                    {
                        RequireOpaque(frames[i]);
                        await pipe.WriteAsync(frames[i]);
                        FinishWrite(i);
                    }
                    await pipe.CompleteAsync();
                }
                else if (backend is "cli-shared" or "cli-path")
                {
                    var executable = backend == "cli-shared" ? shared : "ffmpeg";
                    await using var output = FFmpeg.Mp4(path, executable: executable);
                    for (var i = 0; i < n; i++)
                    {
                        await output.WriteAsync(new VideoFrame(i, Fps, size, frames[i]), CancellationToken.None);
                        FinishWrite(i);
                    }
                    await output.CompleteAsync(CancellationToken.None);
                }
                else
                {
                    using INativeEncoder encoder = backend.StartsWith("autogen", StringComparison.Ordinal)
                        ? new AutoGenEncoder(path, width, size.Height, Fps, scaleThreads, nvenc)
                        : new SdcbEncoder(path, width, size.Height, Fps, scaleThreads, nvenc);
                    for (var i = 0; i < n; i++)
                    {
                        RequireOpaque(frames[i]);
                        encoder.Write(frames[i], i);
                        FinishWrite(i);
                    }
                    encoder.Complete();
                }

                void FinishWrite(int i)
                {
                    if (gpu != null && (i % 8 == 0 || i == n - 1)) peak = Math.Max(peak, gpu.ReadUsedMiB());
                    times[i] = Measure(ref last);
                }

                var end = Stopwatch.GetTimestamp();
                var wall = Stopwatch.GetElapsedTime(start, end).TotalMilliseconds;
                var managed = GC.GetTotalAllocatedBytes(true) - allocated;
                var cpuMs = TimeSpan.FromTicks(meter.ReadCpuTicks() - cpu).TotalMilliseconds;
                if (round == 0)
                {
                    if (!backend.StartsWith("cli-", StringComparison.Ordinal)) CheckRuntime(backend);
                    continue;
                }

                var writes = times[1..];
                Array.Sort(writes);
                var p95 = writes[(int)Math.Ceiling(writes.Length * 0.95) - 1];
                var rate = n * 1000 / wall;
                var finish = Stopwatch.GetElapsedTime(last, end).TotalMilliseconds;
                results.Add(new
                {
                    Backend = backend, Round = round,
                    NativeScaleThreads = backend is "cli-shared" or "cli-path" or "cli-nv" || nvenc?.DirectRgba == true
                        ? (int?)null : scaleThreads,
                    NvencCq = nvenc == null ? null : cq,
                    GpuBaselineMiB = gpu == null ? (int?)null : baseline,
                    GpuPeakDeltaMiB = gpu == null ? (int?)null : peak - baseline,
                    Frames = n, size.Width, size.Height, Fps,
                    WallMs = wall, CpuMs = cpuMs, Throughput = rate, ManagedBytes = managed,
                    WriteP95Ms = p95, OverBudget = writes.Count(ms => ms > 1000d / Fps),
                    FinishMs = finish, VideoBytes = new FileInfo(path).Length, WriteMs = times
                });
                Console.WriteLine($"{round}: {backend,-10} {rate,6:F1} fps {wall,6:F0} ms, " +
                    $"CPU {cpuMs,6:F0} ms, p95 {p95,5:F2} ms, close {finish,5:F1} ms" +
                    (gpu == null ? "" : $", GPU +{peak - baseline} MiB"));
            }
        }

        var report = Path.Combine(folder, "results.json");
        await File.WriteAllTextAsync(report, JsonSerializer.Serialize(results));
    }

    private static double Measure(ref long last)
    {
        var now = Stopwatch.GetTimestamp();
        var elapsed = Stopwatch.GetElapsedTime(last, now);
        last = now;
        return elapsed.TotalMilliseconds;
    }

    // Same alpha scan as Mp4Output.Flatten's opaque path. Do not give either native
    // backend a free pass over the whole input. Transparent shots are outside this test.
    private static void RequireOpaque(ReadOnlySpan<byte> pixels)
    {
        var first = 0;
        while (first < pixels.Length && pixels[first + 3] == 255) first += 4;
        if (first < pixels.Length) throw new InvalidDataException("An opaque fixture is required.");
    }

    private static byte[][] ReadFrames(string source, PixelSize size, int count)
    {
        // Decode once outside the measurement. Every path borrows the same RGBA arrays.
        var filter = $"scale={size.Width}:{size.Height}:force_original_aspect_ratio=decrease,pad={size.Width}:{size.Height}:(ow-iw)/2:(oh-ih)/2";
        var info = new ProcessStartInfo("ffmpeg")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            ArgumentList =
            {
                "-nostdin", "-v", "error", "-i", source, "-map", "0:v:0", "-vf", filter, "-fps_mode", "passthrough",
                "-frames:v", count.ToString(CultureInfo.InvariantCulture), "-pix_fmt", "rgba", "-f", "rawvideo", "pipe:1"
            }
        };
        using var decoder = Process.Start(info) ?? throw new InvalidOperationException("Could not start input decoder.");
        var frames = new byte[count][];
        try
        {
            for (var i = 0; i < count; i++)
            {
                frames[i] = GC.AllocateUninitializedArray<byte>(checked(size.Width * size.Height * 4));
                decoder.StandardOutput.BaseStream.ReadExactly(frames[i]);
            }
            decoder.WaitForExit();
            if (decoder.ExitCode != 0) throw new InvalidDataException("Source decode failed.");
        }
        catch
        {
            if (!decoder.HasExited) decoder.Kill();
            throw;
        }
        return frames;
    }

    private static void CheckRuntime(string backend)
    {
        using var process = Process.GetCurrentProcess();
        var codec = process.Modules.Cast<ProcessModule>().Single(m => m.ModuleName.Equals("avcodec-61.dll", StringComparison.OrdinalIgnoreCase));
        var expected = Path.Combine(AppContext.BaseDirectory, "runtimes", "win-x64", "native", "avcodec-61.dll");
        if (!string.Equals(expected, codec.FileName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Unexpected runtime: {codec.FileName}");
        Console.WriteLine($"{backend}: {codec.FileName}");
    }
}
