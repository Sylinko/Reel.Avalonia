# Find the clocks that change a shot

When two takes of the [same chat](README.md) diverge, start with **Diagnose**. It records which stopwatch values are actually used together. Then replay one reviewed group at a time and compare the raw window pixels. Only **Recorded** uses the hand-written list of animation methods.

## Observe first, then replay without rebuilding

Use the [Windows setup and paired commands](README.md#record-without-editing-application-source) with `$config = 'Diagnose'`. For the historical comparison below set `REEL_STREAM=prepared` and `REEL_REDRAW=1`. For the [asynchronous experiment](README.md#normal-and-stalled-takes) use `REEL_STREAM=burst` and `REEL_REDRAW=0`. Without a plan both observe the application's own stopwatch reads on real time. Each take writes `clocks.json` beside `trace.json` and `frames.raw`.

1. In the observation report, read `Groups` first. For each site ID, look up `Sites[id]` for the original method, IL offset, operation, hit count and zero-based frames. `Source` is the nearest preceding visible sequence point if symbols are available. In observation mode `ElapsedMilliseconds` keeps every elapsed-to-now interval in call order. `Frames` lists distinct steps, so one frame can account for several intervals.
2. Compare the groups from both runs. Review the code behind the endpoints. A timestamp shared across frames is a lead, not a reason to change a timeout, a request throttle or a log timer.
3. Copy the report and set **only** `UseShotTime` to `true` on the group under test. Use a fresh output directory. Each build assigns new module IDs; the plan must come from the same two binaries.

```powershell
# Continue in the same shell, after running the observation pair.
$plan = Join-Path $root 'review.json'
Copy-Item "$root/stalled/clocks.json" $plan
# Edit UseShotTime in $plan before running the next block.
```

```powershell
$env:REEL_CLOCK_PLAN = $plan
$pair = Join-Path $root "pair-$(Get-Date -Format yyyyMMdd-HHmmss)"
try {
    $env:REEL_REFERENCE = $null
    $env:REEL_DELAY = '0'
    $env:REEL_SAMPLE_DIR = "$pair/reference"
    dotnet $shot
    if ($LASTEXITCODE) { throw 'Reference failed' }
    $env:REEL_REFERENCE = $env:REEL_SAMPLE_DIR
    $env:REEL_DELAY = '1'
    $env:REEL_SAMPLE_DIR = "$pair/stalled"
    dotnet $shot
    if ($LASTEXITCODE) { throw 'Stalled take failed' }
} finally {
    $env:REEL_CLOCK_PLAN = $null
}
```

4. Check `Sites[].UsesShotTime` and `Hits` in the replay, then `DifferentFrames` in the stalled trace. Repeat with the other group and with both enabled. A replay does not infer new links: several reads now intentionally return the same value.

## How to read a link

[ClockWeaver](ClockWeaver.cs) instruments direct calls to three static `Stopwatch` methods in the two experiment copies. [ClockProbe](ClockProbe.cs) records calls on the shot thread during each authored step, not initialization or shutdown. [StopwatchFlow](../Diagnostics/StopwatchFlow.cs) matches the exact tick values from earlier `GetTimestamp()` calls to later operands:

- For `GetElapsedTime(start)`, `From` produced the start. `To` is the call reading the current time.
- For `GetElapsedTime(start, end)`, `From` and `To` produced the operands. `Via` identifies the subtraction. The subtraction itself never switches clocks.
- A link reports total uses, uses spanning different output steps, and the interval with the largest absolute difference between real and shot milliseconds. Groups join linked endpoints. `MissingOperands` and `AmbiguousOperands` count unmatched and colliding values, respectively. Neither is guessed.

This is evidence about values in one run, not complete data-flow analysis. Timestamps changed by arithmetic, uninstrumented producers, worker threads, instance stopwatches, wall-clock APIs and task or dispatcher timers can escape observation. Same-frame intervals can matter too. Use the [collision and grouping tests](../Diagnostics/StopwatchFlowTests.cs) with `dotnet test experiments -c Release --filter FullyQualifiedName~StopwatchFlowTests`.

## What changed the prepared chat

The observation pair found **44 sites, 13 active**: nine reads of the current time and four two-operand subtractions. The same two cross-frame groups appeared in both runs. Their six endpoints matched the independently configured Recorded list. In one stalled run the scroll callback measured **174.76 ms** from frame 114 to 115 while the shot advanced **16.67 ms**.

| Groups on shot time | Different RGBA frames out of 204 | Frames with different row translation |
| --- | ---: | ---: |
| Neither (observe) | 105 | 94 |
| Scroll only | 78 | 0 |
| Text reveal only | 82 | 92 |
| Scroll and text reveal | 0 | 0 |

Each row compares an independent normal/stalled pair. The nonzero counts depend on scheduling and probe overhead. The joint pair also matched the archived source-patched reference byte for byte. After rebuilding, a fresh observation and reviewed replay again matched the reference and the Recorded take. Internal snapshot and capture counts still varied.

Two useful counterexamples:

- `ChatMarkdownPresentation.Commit` recorded a timestamp at all eleven updates, including the three stalls. Its paired scheduling read in `Refresh` never ran during these steps. This shot explicitly awaits preparation.
- The deferred-mount check consumed four timestamps within their producing frames. Also switching that group for a stalled run changed zero pixels versus the joint reference. A shot that delays mounting could give a different result.
