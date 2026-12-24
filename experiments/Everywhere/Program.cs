using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Everywhere.AI;
using Everywhere.Chat;
using Everywhere.Common;
using Everywhere.Configuration;
using Everywhere.Harness;
using Everywhere.I18N;
using Everywhere.Modding.Testing;
using Everywhere.StrategyEngine;
using Everywhere.Views;
using LiveMarkdown.Avalonia;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Reel.Avalonia.Capture;
using Reel.Avalonia.Experiments.Everywhere;
using Reel.Avalonia.Timing;
using Tabler.Avalonia;

// One process, one shot. ModTestHost supplies isolated storage and offline services.
var output = Environment.GetEnvironmentVariable("REEL_SAMPLE_DIR")
    ?? throw new InvalidOperationException("Supply a fresh REEL_SAMPLE_DIR for the shot.");
if (Directory.Exists(output))
{
    throw new IOException($"Refusing to overwrite a take: {output}");
}

foreach (var key in new[] { "EVERYWHERE_DATA_DIR", "EVERYWHERE_CACHE_DIR", "EVERYWHERE_USER_DIR" })
{
    Environment.SetEnvironmentVariable(key, null);
}

var injectDelay = Environment.GetEnvironmentVariable("REEL_DELAY") == "1";
var redrawRoot = Environment.GetEnvironmentVariable("REEL_REDRAW") == "1";
var stream = Environment.GetEnvironmentVariable("REEL_STREAM") ?? "prepared";
using var offline = stream switch
{
    "prepared" => null,
    "service" or "burst" => new OfflineReply(),
    _ => throw new ArgumentException("Expected REEL_STREAM=prepared, service or burst.")
};
var trace = new List<object>();
var pixels = new FrameReader();
var shotOrigin = Stopwatch.GetTimestamp();
var timestamp = shotOrigin;
const string clockSlot = "Reel.ShotTimestamp";
var previous = AppContext.GetData(clockSlot);
var hasScrollClock = typeof(ChatMessageItemsControl).GetProperty("StreamingTimestamp", BindingFlags.NonPublic | BindingFlags.Static) != null;
var hasRevealClock = typeof(MarkdownTextBlock).Assembly.GetType("LiveMarkdown.Avalonia.StreamingTextRevealHandler")
    ?.GetProperty("ShotTimestamp", BindingFlags.NonPublic | BindingFlags.Static) != null;
var scrollRead = FindClock(typeof(ChatMessageItemsControl));
var revealRead = FindClock(typeof(MarkdownTextBlock));
var woven = scrollRead != null && revealRead != null;
var configuration = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration;
var expectsWeave = configuration == "Recorded";
if (woven != expectsWeave || (scrollRead == null) != (revealRead == null) || (woven && (hasScrollClock || hasRevealClock)))
{
    throw new InvalidOperationException("Expected a matched pair of original or Recorded assemblies, not mixed clock sources.");
}

using var probe = ClockProbe.Attach(configuration == "Diagnose", typeof(ChatMessageItemsControl).Assembly, typeof(MarkdownTextBlock).Assembly);
if (probe != null && (hasScrollClock || hasRevealClock))
{
    throw new InvalidOperationException("Diagnose requires the original assemblies without source clock patches.");
}

Directory.CreateDirectory(output);
var scrollReads = 0;
var revealReads = 0;
Console.WriteLine($"App shot clock: source scroll={hasScrollClock}, source reveal={hasRevealClock}, Recorded={woven}, configuration={configuration}");
try
{
    if (woven)
    {
        scrollRead?.SetValue(null, (Func<long>)(() =>
        {
            scrollReads++;
            return timestamp;
        }));
        revealRead?.SetValue(null, (Func<long>)(() =>
        {
            revealReads++;
            return timestamp;
        }));
    }
    else if (hasScrollClock || hasRevealClock)
    {
        // Only the older source-patch control needs the process-wide slot.
        AppContext.SetData(clockSlot, (Func<long>)(() => timestamp));
    }

    await ModTestHost.RunAsync(RecordAsync, new ModTestHostOptions
    {
        ShouldAutoLoadStagedMods = false,
        ConfigureServices = services =>
        {
            services.RemoveAll<IStrategyProvider>();
            if (offline != null)
            {
                services.RemoveAll<IModelSessionFactory>();
                services.AddSingleton<IModelSessionFactory>(offline);
            }
        }
    });
}
finally
{
    scrollRead?.SetValue(null, null);
    revealRead?.SetValue(null, null);
    if (hasScrollClock || hasRevealClock)
    {
        AppContext.SetData(clockSlot, previous);
    }
}

if (woven)
{
    Console.WriteLine($"IL clock reads: scroll={scrollReads}, reveal={revealReads}");
    if (scrollReads == 0 || revealReads == 0)
    {
        throw new InvalidOperationException("The shot did not exercise both IL clocks.");
    }
}
var reference = Environment.GetEnvironmentVariable("REEL_REFERENCE");
var differentFrames = reference == null ? null : pixels.Differences(Path.Combine(reference, "frames.raw"));
if (differentFrames != null)
{
    Console.WriteLine($"Different output frames: {differentFrames.Count}/{trace.Count}");
}

var info = new
{
    Fps = 60, Stream = stream, RedrawRoot = redrawRoot, Configuration = configuration, HasClockPlan = probe?.HasPlan ?? false,
    ScrollClock = probe?.HasPlan == true ? (bool?)null : hasScrollClock || woven,
    RevealClock = probe?.HasPlan == true ? (bool?)null : hasRevealClock || woven,
    Woven = woven, ScrollReads = scrollReads, RevealReads = revealReads,
    pixels.Width, pixels.Height, pixels.Format, Stopwatch.Frequency, InjectDelay = injectDelay,
    Avalonia = VersionOf(typeof(Compositor)), Everywhere = VersionOf(typeof(ChatWindow)),
    Markdown = VersionOf(typeof(MarkdownTextBlock)), DifferentFrames = differentFrames, Frames = trace
};
await File.WriteAllTextAsync(Path.Combine(output, "trace.json"), JsonSerializer.Serialize(info, new JsonSerializerOptions { WriteIndented = true }));
probe?.WriteReport(output);
pixels.Write(Path.Combine(output, "frames.raw"));
Console.WriteLine($"Recorded {trace.Count} frames, {pixels.Width}x{pixels.Height} {pixels.Format}: {output}");

static FieldInfo? FindClock(Type type) => type.Assembly.GetType("Reel.Experiments.ReelShotClock")?.GetField("Read");

static string? VersionOf(Type type) => type.Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

async Task RecordAsync(ModTestHost host)
{
    var app = Application.Current ?? throw new InvalidOperationException("Headless application missing.");
    LocaleManager.CurrentLocale = LocaleName.ZhHans;
    app.RequestedThemeVariant = ThemeVariant.Light;
    // Match App.axaml. ModTestHost already includes Everywhere's Character reveal style.
    app.Styles.Insert(1, new StyleInclude(new Uri("avares://Everywhere.Core/App.axaml"))
    {
        Source = new Uri("avares://LiveMarkdown.Avalonia/Styles.axaml")
    });
    AppearanceManager.Shared.FontFamily = "MiSans";
    AppearanceManager.Shared.FontSize = 16;
    AppearanceManager.Shared.UpdateAccentColor(null);
    var assistant = new CustomAssistant
    {
        Name = "通用助手",
        Configuration = new AdvancedAssistantConfiguration(),
        Icon = new ColoredIcon(ColoredIconType.Tabler, Colors.White, Color.Parse("#7462D6")) { Kind = TablerIconKind.Planet }
    };
    var settings = host.Services.GetRequiredService<Settings>();
    if (offline != null)
    {
        settings.ChatWindow.AutomaticallyGenerateTitle = false;
        assistant.Configuration.ModelId = "offline-shot";
        assistant.IsToolCallEnabled = false;
    }
    var model = settings.Model;
    model.CustomAssistants.Add(assistant);
    model.SelectedCustomAssistant = assistant;
    var context = host.Services.GetRequiredService<IChatContextManager>().Current;
    var window = host.Services.GetRequiredService<ChatWindow>();
    window.Initialize();
    window.SizeToContent = SizeToContent.Manual;
    window.Width = 600;
    window.Height = 360;
    window.IsWindowPinned = false;
    using var capture = new HeadlessFrameSource(window, pixels.Observe);
    Task? generation = null;
    try
    {
        window.Show();
        window.Activate();
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var question = new UserChatMessage("剪辑时，怎么让「咚」刚好落在两个人撞上的那一帧", []);
        if (offline != null)
        {
            // Let normal startup and request admission finish before controlling the clock.
            var service = host.Services.GetRequiredService<IChatService>();
            generation = offline.Start(context, service, assistant, question);
            if (await Task.WhenAny(offline.Ready, generation).WaitAsync(TimeSpan.FromSeconds(15)) == generation)
            {
                await generation;
                throw new InvalidOperationException("Generation ended without calling the model.");
            }
        }
        await PlayAsync(window, context, question, generation);
    }
    finally
    {
        try
        {
            offline?.Complete();
            if (generation != null)
            {
                if (!generation.IsCompleted)
                {
                    context.Cancel();
                    try
                    {
                        await generation.WaitAsync(TimeSpan.FromSeconds(5));
                    }
                    catch (OperationCanceledException) when (generation.IsCanceled)
                    {
                        // Preserve the original recording failure after cancelling the request.
                    }
                }
                else
                {
                    await generation;
                }
            }
        }
        finally
        {
            window.Close();
        }
    }
}

async Task PlayAsync(ChatWindow window, ChatContext context, UserChatMessage question, Task? generation)
{
    var viewport = window.FindControl<ScrollViewer>("ChatMessageScrollViewer") ?? throw new InvalidOperationException("Missing transcript.");
    var root = ElementComposition.GetElementVisual(viewport) ?? throw new InvalidOperationException("No compositor.");
    // Request the window's real painted background when testing full-surface redraws.
    // Partial redraws can otherwise change a few antialiased pixels on rounded corners.
    var background = redrawRoot
        ? viewport.GetVisualAncestors().OfType<Border>().Single(b => b.TemplatedParent == window && b.ClipToBounds)
        : null;
    var snapshot = typeof(MarkdownTextBlock).GetProperty("ActiveRevealSnapshot", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new MissingMemberException("MarkdownTextBlock.ActiveRevealSnapshot");
    using var server = new ManualCompositionClock(root.Compositor);
    using var media = new ManualMediaClock(root.Compositor);
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    using var dispatcher = offline == null ? null : new ManualDispatcherClock(root.Compositor);
    var prepared = offline == null ? new PreparedReply(context, question) : null;
    var chunks = new Dictionary<int, string>
    {
        [18] = "先把播放头",
        [24] = "停在两个人",
        [30] = "**刚碰到**的那一帧。",
        [52] = "\n\n1. 打开时间线上的",
        [60] = "**吸附**，就是那块小磁铁。",
        [80] = "\n2. 拖动「咚」的音频片段，",
        [88] = "让波形的第一个尖峰对准播放头。",
        [106] = "\n3. 从碰撞前一点开始回放，",
        [115] = "听听看。",
        [132] = "\n\n如果开头有一段静音，",
        [140] = "记得先把它剪掉。"
    };
    var expected = string.Concat(chunks.Values);
    // This fixture uses bold and three numbered items. Their markers aren't in the text runs.
    var expectedText = System.Text.RegularExpressions.Regex.Replace(expected, @"(?m)^\d+\. |\*\*|\n", "");
    if (stream == "burst")
    {
        // Same response, four consecutive frame arrivals per phrase.
        var phrases = chunks;
        chunks = [];
        foreach (var (start, phrase) in phrases)
        {
            for (var part = 0; part < 4; part++)
            {
                chunks.Add(start + part, phrase[(part * phrase.Length / 4)..((part + 1) * phrase.Length / 4)]);
            }
        }
    }
    var offered = 0;
    var sawReveal = false;
    var maxScroll = 0d;
    var maxShift = 0d;
    try
    {
        if (prepared != null)
        {
            await prepared.InitializeAsync(timeout.Token);
        }
        var previousVersion = 0L;
        var previousCapture = 0;
        for (var i = 0; i < 204; i++)
        {
            timeout.Token.ThrowIfCancellationRequested();
            var position = TimeSpan.FromTicks((i * TimeSpan.TicksPerSecond + 30) / 60);
            if (dispatcher == null)
            {
                SetTimestamp(position);
                server.AdvanceTo(position);
                media.AdvanceTo(position);
            }
            else
            {
                dispatcher.PumpTo(position, media, server, SetTimestamp);
            }

            void SetTimestamp(TimeSpan at)
            {
                timestamp = shotOrigin + (long)Math.Round(at.TotalSeconds * Stopwatch.Frequency);
                probe?.BeginStep(i, at, timestamp);
            }
            if (injectDelay && i is 24 or 88 or 115)
            {
                // Deliberately occupy the UI thread between adjacent deltas, not the renderer.
                Thread.Sleep(160);
            }

            if (chunks.TryGetValue(i, out var text))
            {
                offered++;
                if (offline != null)
                {
                    offline.Offer(text);
                    // EOF follows the last token. Keep sampling while the consumer
                    // finishes and the window switches back to the send button.
                    if (offered == chunks.Count)
                    {
                        offline.Complete();
                    }
                }
                else if (prepared != null)
                {
                    await prepared.AppendAsync(text, timeout.Token);
                }
            }

            if (prepared != null && i == 168)
            {
                await prepared.CompleteAsync();
            }

            var raf = Pump(window);
            if (background is not null)
            {
                PaintRoot(root.Compositor, background, pixels);
            }
            if (Math.Abs((raf - media.Origin - position).Ticks) > 1)
            {
                throw new InvalidOperationException($"Unexpected UI time on frame {i}: {raf - media.Origin} vs {position}");
            }

            var renderer = viewport.GetVisualDescendants().OfType<BetterMarkdownRenderer>().SingleOrDefault(r => r.IsEffectivelyVisible);
            var blocks = renderer?.GetVisualDescendants().OfType<MarkdownTextBlock>().Where(b => b.IsEffectivelyVisible).ToArray() ?? [];
            var source = context.Presentation.Rows.OfType<AssistantTextOutputPresentationRow>().SingleOrDefault()?.TextSpan.ContentMarkdownBuilder;
            var version = renderer?.DocumentUpdate?.Version ?? 0;
            var sourceVersion = source?.Version ?? 0;
            if (version < previousVersion || version > sourceVersion ||
                (prepared != null && version != offered) ||
                (version > 0 && (blocks.Length == 0 || renderer?.StreamingRevealMode != MarkdownStreamingRevealMode.Character)))
            {
                throw new InvalidOperationException($"Frame {i}: document {previousVersion} -> {version}, source {sourceVersion}, blocks={blocks.Length}.");
            }

            if (i == 203)
            {
                Console.WriteLine($"Final: offered={offered}, consumed={offline?.Consumed}, source={sourceVersion}, visible={version}, busy={context.IsBusy}");
                Console.WriteLine($"Layout: {string.Join(" | ", blocks.Select(b => b.LayoutText))}");
                if (generation is { IsCompleted: false })
                {
                    throw new InvalidOperationException("The offline request is still running at the end of the shot.");
                }
                if (source?.CaptureSnapshot().Text != expected || string.Concat(blocks.Select(b => b.LayoutText)) != expectedText ||
                    version != sourceVersion || version == 0 ||
                    (offline != null && offline.Consumed != offered))
                {
                    throw new InvalidOperationException("Reply did not reach its complete document by the end of the shot.");
                }
            }

            var active = blocks.Count(b => snapshot.GetValue(b) != null);
            var shift = viewport.GetVisualDescendants().OfType<Decorator>()
                .Where(d => d.Name == "PART_StreamingContent")
                .Select(d => d.RenderTransform).OfType<TranslateTransform>()
                .Select(transform => Math.Abs(transform.Y)).DefaultIfEmpty().Max();
            if (i == 203 && (active != 0 || shift > 0))
            {
                throw new InvalidOperationException($"The reply is still animating at the end of the shot: reveal={active}, shift={shift}.");
            }
            sawReveal |= active > 0;
            maxScroll = Math.Max(maxScroll, viewport.Offset.Y);
            maxShift = Math.Max(maxShift, shift);
            var latest = pixels.Sample();
            probe?.EndStep();
            var held = latest.Capture == previousCapture;
            var serverTime = latest.Time - server.Origin;
            if (redrawRoot && held)
            {
                throw new InvalidOperationException($"No fresh framebuffer after requesting a redraw at step {i}.");
            }

            // An intermediate deadline can publish the most recent framebuffer.
            // Keep its actual time instead of stamping it with the output position.
            if (!held && (serverTime > position + TimeSpan.FromTicks(1) ||
                ((redrawRoot || dispatcher == null) && Math.Abs((serverTime - position).Ticks) > 1)))
            {
                throw new InvalidOperationException($"Fresh framebuffer time {serverTime} does not match step {position}.");
            }

            previousCapture = latest.Capture;
            trace.Add(new
            {
                Index = i, PositionTicks = position.Ticks, RafTicks = (raf - media.Origin).Ticks,
                ServerTicks = serverTime.Ticks, latest.Timestamp, latest.Capture, Held = held,
                Offered = offered, Consumed = offline?.Consumed, SourceVersion = sourceVersion,
                GenerationCompleted = generation?.IsCompletedSuccessfully,
                Version = version, Blocks = blocks.Length, Active = active, Scroll = viewport.Offset.Y,
                Shift = shift, context.IsBusy
            });
            if (version != previousVersion || chunks.ContainsKey(i) || i is 0 or 168 or 203)
            {
                Console.WriteLine($"{i,3}: v{version}/{sourceVersion} blocks={blocks.Length} animating={active} scroll={viewport.Offset.Y:F2} shift={shift:F2} busy={context.IsBusy}");
            }
            previousVersion = version;
        }

        Console.WriteLine($"Reveal={sawReveal}, scroll={maxScroll}, shift={maxShift}");
        if (!sawReveal || maxScroll <= 0 || maxShift <= 0 || context.IsBusy || !context.Presentation.HasMultipleMessages)
        {
            throw new InvalidOperationException("The shot did not exercise the expected reply states.");
        }
    }
    finally
    {
        probe?.EndStep();
        if (prepared != null) await prepared.CompleteAsync();
    }
}

static void PaintRoot(Compositor compositor, Border background, FrameReader pixels)
{
    // Finish the requested full paint last. RunJobs() without a priority floor can
    // fire a real HeadlessRenderTimer tick after it and leave a partial redraw instead.
    var before = pixels.Captures;
    background.InvalidateVisual();
    var batch = compositor.RequestCompositionBatchCommitAsync();
    for (var attempt = 0; attempt < 8 && !batch.Rendered.IsCompleted; attempt++)
    {
        Dispatcher.UIThread.RunJobs(DispatcherPriority.Render);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    }

    if (!batch.Rendered.IsCompletedSuccessfully || pixels.Captures == before)
    {
        throw new InvalidOperationException("The requested root paint did not publish a framebuffer.");
    }
}

static TimeSpan Pump(Window window)
{
    TimeSpan? result = null;
    window.RequestAnimationFrame(time => result = time);
    for (var attempt = 0; attempt < 8; attempt++)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        if (result is { } time)
        {
            return time;
        }
    }

    throw new TimeoutException("No animation pulse after flushing pending commits.");
}

internal sealed class FrameReader
{
    public int Captures => _count;
    public int Width { get; private set; }
    public int Height { get; private set; }
    public string? Format { get; private set; }
    private readonly List<byte[]> _frames = [];
    private byte[] _latest = [];
    private int _count;
    private TimeSpan _time;
    private long _timestamp;

    public void Observe(RenderedFrame frame)
    {
        if (frame.Format.BitsPerPixel != 32)
        {
            throw new InvalidOperationException("Expected 32-bit framebuffer.");
        }

        if (_frames.Count != 0 && (Width != frame.Size.Width || Height != frame.Size.Height || Format != frame.Format.ToString()))
        {
            throw new InvalidOperationException("Framebuffer layout changed during the fixed-size shot.");
        }

        Width = frame.Size.Width;
        Height = frame.Size.Height;
        Format = frame.Format.ToString();
        var stride = 4 * Width;
        if (_latest.Length != stride * Height)
        {
            _latest = new byte[stride * Height];
        }

        for (var y = 0; y < Height; y++)
        {
            frame.Pixels.Slice(y * frame.RowBytes, stride).CopyTo(_latest.AsSpan(y * stride));
        }

        _count++;
        _time = frame.CompositionTime;
        _timestamp = frame.CaptureTimestamp;
    }

    public (int Capture, TimeSpan Time, long Timestamp) Sample()
    {
        if (_count == 0)
        {
            throw new InvalidOperationException("No frames captured.");
        }

        _frames.Add(_latest.ToArray());
        return (_count, _time, _timestamp);
    }

    // Compare the entire sampled window before video encoding, including alpha.
    public List<int> Differences(string path)
    {
        using var source = File.OpenRead(path);
        var buffer = new byte[_latest.Length];
        var differences = new List<int>();
        for (var i = 0; i < _frames.Count; i++)
        {
            source.ReadExactly(buffer);
            if (!buffer.AsSpan().SequenceEqual(_frames[i]))
            {
                differences.Add(i);
            }
        }

        if (source.Position != source.Length)
        {
            throw new InvalidDataException("The reference contains more data than this take.");
        }

        return differences;
    }

    public void Write(string path)
    {
        using var stream = File.Create(path);
        foreach (var frame in _frames)
        {
            stream.Write(frame);
        }
    }
}
