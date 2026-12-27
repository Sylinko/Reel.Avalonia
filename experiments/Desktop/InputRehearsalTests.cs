using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Reel.Avalonia.Samples.Desktop;
using Reel.Avalonia.Samples.Desktop.Input;

namespace Reel.Avalonia.Experiments.Desktop;

[Explicit("Records the Desktop sample with real Headless input. Requires FFmpeg with libx264.")]
public sealed class InputRehearsalTests
{
    [AvaloniaTest]
    public async Task Record_WhenOperatingStoreWithMouseAndKeyboard_AlignsInputWithShotCues()
    {
        var directory = Environment.GetEnvironmentVariable("REEL_INPUT_DEMO_DIR")
            ?? Path.Combine(TestContext.CurrentContext.WorkDirectory, "artifacts");
        Directory.CreateDirectory(directory);
        var video = Path.Combine(directory, $"store-{Guid.NewGuid():N}.mp4");
        var window = new StoreWindow(speed: 1);
        using var recorder = WindowRecorder.Attach(window);
        try
        {
            window.Show();
            window.SetRenderScaling(2);
            var buttons = window.GetVisualDescendants().OfType<Button>().ToArray();
            var primary = buttons.Single(b => b.Content is string);
            var circle = buttons.Single(b => b.Content is Panel);
            var nowTicks = 0L;
            long ReadClock() => nowTicks;
            var input = new WindowInput(window, ReadClock, moveHz: 60);
            Take take;
            using (input)
            {
                take = await recorder.RecordAsync(FFmpeg.Mp4(video), 60, shot =>
                {
                    void Cue(int frame)
                    {
                        shot.AdvanceToFrame(frame);
                        nowTicks = shot.Position.Ticks;
                    }

                    var cursor = new Point(318, 333);
                    window.MouseMove(cursor);
                    Cue(12);
                    Glide(Center(primary), 43, -28);
                    Click(47, 53, "open");
                    Cue(69);
                    Glide(Center(circle), 96, 24);
                    Click(100, 106, "select");

                    Cue(130);
                    Assert.That(primary.Focus(), Is.True);
                    Cue(139);
                    window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
                    Cue(147);
                    window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
                    shot.Mark("install");
                    Assert.That(window.Step, Is.EqualTo(3));
                    Glide(new Point(426, 351), 176, 16);

                    shot.RunUntil(window.Installation, maxFrames: 70);
                    shot.Mark("installed");
                    return shot.CutAtFrame(270);

                    void Click(int down, int up, string name)
                    {
                        Cue(down);
                        window.MouseDown(cursor, MouseButton.Left);
                        Cue(up);
                        window.MouseUp(cursor, MouseButton.Left);
                        shot.Mark(name);
                    }

                    void Glide(Point target, int end, double arc)
                    {
                        var start = shot.Frame;
                        var from = cursor;
                        for (var frame = start + 1; frame <= end; frame++)
                        {
                            Cue(frame);
                            var t = (double)(frame - start) / (end - start);
                            var u = t * t * (3 - 2 * t);
                            cursor = new Point(
                                from.X + (target.X - from.X) * u,
                                from.Y + (target.Y - from.Y) * u + arc * 4 * u * (1 - u));
                            window.MouseMove(cursor);
                        }
                    }
                });
            }

            await input.SaveAsync(video, take.Fps, take.FrameCount, static ticks => ticks, "Headless", CancellationToken.None);
            await TestContext.Out.WriteLineAsync(video);
            var rows = File.ReadLines(Path.ChangeExtension(video, ".input.jsonl"))
                .Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
            var actions = rows.Where(row => Kind(row) != "Move").ToArray();
            // One input per authored motion frame, even where TimeSpan rounds the cue down by a fraction of a tick.
            int[] movingFrames = [0, .. Enumerable.Range(13, 31), .. Enumerable.Range(70, 27), .. Enumerable.Range(148, 29)];
            using (Assert.EnterMultipleScope())
            {
                Assert.That(window.Step, Is.EqualTo(4));
                Assert.That(window.AnimationProgress, Is.EqualTo(1));
                Assert.That((take.Width, take.Height), Is.EqualTo((1360, 824)));
                Assert.That(rows.Where(row => Kind(row) == "Move").Select(Frame), Is.EqualTo(movingFrames));
                Assert.That(actions.Select(Kind), Is.EqualTo(["Down", "Up", "Down", "Up", "KeyDown", "KeyUp"]));
                Assert.That(actions.Select(Frame), Is.EqualTo([47, 53, 100, 106, 139, 147]));
                Assert.That(actions.Take(4).Select(row => row.GetProperty("Button").GetString()), Is.All.EqualTo("Left"));
                Assert.That(actions.TakeLast(2).Select(row => row.GetProperty("Key").GetString()), Is.All.EqualTo("Space"));
                Assert.That(Position(actions[0]), Is.EqualTo(Center(primary) * 2));
                Assert.That(Position(actions[2]), Is.EqualTo(Center(circle) * 2));
            }

            Point Center(Button button) => button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)
                ?? throw new InvalidOperationException("Button is not attached to the rehearsal window.");
        }
        finally
        {
            window.Close();
        }
    }

    private static string? Kind(JsonElement row) => row.GetProperty("Kind").GetString();

    private static int Frame(JsonElement row) => row.GetProperty("Frame").GetInt32();

    private static Point Position(JsonElement row) => new(row.GetProperty("X").GetDouble(), row.GetProperty("Y").GetDouble());
}
