using Avalonia;
using Avalonia.Headless;
using Avalonia.Media;
using Reel.Avalonia;
using Reel.Avalonia.Samples.Everywhere;

var directory = Environment.GetEnvironmentVariable("REEL_SAMPLE_DIR")
    ?? Path.Combine("artifacts", "chat-v1", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
var output = Path.GetFullPath(Path.Combine(directory, "Everywhere.mp4"));

var scale = Environment.GetEnvironmentVariable("REEL_SAMPLE_SCALE") switch
{
    null or "1" => 1,
    "2" => 2,
    _ => throw new ArgumentException("Use REEL_SAMPLE_SCALE=1 or 2.")
};

var script = new (int Frame, string Text)[]
{
    (18, "先把播放头"),
    (24, "停在两个人"),
    (30, "**刚碰到**的那一帧。"),
    (52, "\n\n1. 打开时间线上的"),
    (60, "**吸附**，就是那块小磁铁。"),
    (80, "\n2. 拖动「咚」的音频片段，"),
    (88, "让波形的第一个尖峰对准播放头。"),
    (106, "\n3. 从碰撞前一点开始回放，"),
    (115, "听听看。"),
    (132, "\n\n如果开头有一段静音，"),
    (140, "记得先把它剪掉。")
};

// Leave at least one sample for the last fragment before checking the layout.
var firstCut = script[^1].Frame + 2;
if (!int.TryParse(Environment.GetEnvironmentVariable("REEL_SAMPLE_CUT") ?? "204", out var cut) || cut < firstCut)
{
    throw new ArgumentException($"Use REEL_SAMPLE_CUT={firstCut} or later.");
}

await ChatFixture.RunAsync(async chat =>
{
    using var recorder = WindowRecorder.Attach(chat.Window);
    chat.Window.Show();
    if (scale == 2)
    {
        // Render at twice the pixel density without changing the layout in DIPs.
        chat.Window.SetRenderScaling(scale);
    }
    chat.Window.Activate();
    await chat.BeginReplyAsync("剪辑时，怎么让「咚」刚好落在两个人撞上的那一帧");

    var take = await recorder.RecordAsync(
        output: FFmpeg.Mp4(output, background: Color.Parse("#DDE6F4")),
        fps: 60,
        play: shot =>
        {
            foreach (var (frame, text) in script)
            {
                shot.AdvanceToFrame(frame);
                if (frame == script[0].Frame)
                {
                    shot.Mark("reply.start");
                }
                chat.Model.Offer(text);
            }

            chat.Model.Complete();
            shot.Mark("reply.eof");

            // Require each transition to appear and settle for 100 ms before the cut.
            shot.ExpectMotion("reply.lastLine", PixelRect.FromRect(new Rect(12, 188, 304, 40), scale), minTailFrames: 6);
            shot.ExpectMotion("composer.button", PixelRect.FromRect(new Rect(550, 308, 40, 40), scale), minTailFrames: 6);
            shot.RunUntil(chat.Generation, maxFrames: Math.Min(50, cut - 1 - shot.Frame));
            shot.Mark("reply.completed");

            // The button transition and text reveal can outlive the task.
            shot.AdvanceToFrame(cut - 1);
            chat.VerifyReply(string.Concat(script.Select(item => item.Text)), script.Length);
            return shot.CutAtFrame(cut);
        });

    if (take.Width != 600 * scale || take.Height != 360 * scale || take.FrameCount != cut || take.DroppedFrames != 0)
    {
        throw new InvalidOperationException($"Unexpected take: {take.Width}x{take.Height}, {take.FrameCount} frames, {take.DroppedFrames} dropped.");
    }
    Console.WriteLine($"{take.Width}x{take.Height}, {take.FrameCount} frames ({take.HeldFrames} held): {output}");
    var sheet = await FFmpeg.SaveContactSheetAsync(take, output);
    Console.WriteLine($"Review: {take.Review.Status} | {sheet}");
    foreach (var finding in take.Review.Findings)
    {
        Console.WriteLine($"{finding.Region} [{finding.StartFrame}, {finding.EndFrame}): {finding.Kind} " +
            $"(observed {finding.ObservedFrames}, limit {finding.LimitFrames} frames).");
    }

    var completed = take.Markers.Single(marker => marker.Name == "reply.completed").Frame;
    Console.WriteLine($"reply.completed: {completed}; last whole-window change: {take.Diagnostics.LastChangedFrame}.");
    foreach (var region in take.Regions)
    {
        var last = region.LastChangedFrame?.ToString() ?? "none";
        Console.WriteLine($"{region.Name}: last change {last}, {region.TailFrames} unchanged frames before the cut.");
    }
    Console.WriteLine($"Wall-time intervals: slow steps = {take.SlowSteps.Count}, writer waits = {take.WriterWaits.Count}.");
});
