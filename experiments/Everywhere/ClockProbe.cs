using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Reel.Avalonia.Experiments.Diagnostics;

namespace Reel.Avalonia.Experiments.Everywhere;

// One isolated, UI-thread-rendered shot. Real reads are the default, even in Diagnose.
internal sealed class ClockProbe : IDisposable
{
    public bool HasPlan => _selected.Count != 0;

    private readonly List<Site> _sites = [];
    private readonly List<StopwatchObservation> _observations = [];
    private readonly List<FieldInfo> _callbacks = [];
    private readonly HashSet<int> _selected = [];
    private readonly Guid[] _modules;
    private int _frame = -1;
    private int _thread;
    private long _position;
    private long _timestamp;

    private ClockProbe(Type[] probes, string? plan)
    {
        _modules = probes.Select(t => t.Module.ModuleVersionId).ToArray();
        try
        {
            foreach (var probe in probes)
            {
                Register(probe);
            }
            if (plan != null)
            {
                SelectGroups(plan);
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public static ClockProbe? Attach(bool isDiagnostic, params Assembly[] inputs)
    {
        var plan = Environment.GetEnvironmentVariable("REEL_CLOCK_PLAN");
        var probes = inputs.Select(a => a.GetType("Reel.Experiments.StopwatchProbe")).OfType<Type>().ToArray();
        var expectedCount = isDiagnostic ? inputs.Length : 0;
        if (probes.Length != expectedCount || (!isDiagnostic && plan != null))
        {
            throw new InvalidOperationException("Clock probes and plans require a matching Diagnose build.");
        }
        return isDiagnostic ? new ClockProbe(probes, plan) : null;
    }

    public void BeginStep(int frame, TimeSpan position, long timestamp)
    {
        _thread = Environment.CurrentManagedThreadId;
        _position = position.Ticks;
        _timestamp = timestamp;
        _frame = frame;
    }

    public void EndStep() => _frame = -1;

    public void Dispose()
    {
        EndStep();
        foreach (var field in _callbacks)
        {
            field.SetValue(null, null);
        }
        _callbacks.Clear();
    }

    public void WriteReport(string directory)
    {
        // Replayed sites deliberately share timestamps; infer links on real reads only.
        var flow = HasPlan ? null : StopwatchFlow.Analyze(_observations);
        var calls = _observations.ToLookup(o => o.Site);
        var sites = _sites.Select((site, id) =>
        {
            var hits = calls[id];
            return new
            {
                Id = id, site.Assembly, site.Method, site.Offset, site.Source, site.Operation,
                UsesShotTime = _selected.Contains(id), Hits = hits.Count(),
                Frames = hits.Select(h => h.Frame).Distinct().ToArray(),
                // Keep individual intervals so a throttle can be checked against
                // its actual threshold, not just the largest clock discrepancy.
                ElapsedMilliseconds = !HasPlan && site.Operation == StopwatchOperation.ElapsedToNow
                    ? hits.Select(h => Stopwatch.GetElapsedTime(h.Start, h.End).TotalMilliseconds).ToArray()
                    : null
            };
        }).ToArray();
        var groups = flow?.Groups.Select(g => new
        {
            UseShotTime = false, g.Sites, g.CrossFrameUses, g.Links
        }).ToArray();
        var report = new
        {
            Mode = HasPlan ? "Replay" : "Observe", Modules = _modules, Groups = groups,
            flow?.MissingOperands, flow?.AmbiguousOperands, Sites = sites
        };
        var options = new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
        File.WriteAllText(Path.Combine(directory, "clocks.json"), JsonSerializer.Serialize(report, options));
        Console.WriteLine($"Clock probe: {sites.Count(s => s.Hits > 0)}/{sites.Length} sites active, {_selected.Count} selected.");
        foreach (var group in flow?.Groups ?? [])
        {
            var labels = group.Sites.Select(id => $"{id} {_sites[id].Method}");
            Console.WriteLine($"  {group.CrossFrameUses} cross-step uses: {string.Join(", ", labels)}");
        }
    }

    private void Register(Type probe)
    {
        var offset = _sites.Count;
        var catalog = probe.GetField("Catalog")?.GetRawConstantValue() as string
            ?? throw new MissingFieldException(probe.FullName, "Catalog");
        foreach (var line in catalog.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = line.Split('\t');
            _sites.Add(new Site(probe.Assembly.GetName().Name, fields[1], fields[2], fields[3],
                (StopwatchOperation)int.Parse(fields[0])));
        }

        var field = probe.GetField("Read") ?? throw new MissingFieldException(probe.FullName, "Read");
        _callbacks.Add(field);
        field.SetValue(null, (Func<int, long, long, long>)((index, start, end) => Observe(offset + index, start, end)));
    }

    private long Observe(int site, long start, long end)
    {
        if (_frame < 0 || _thread != Environment.CurrentManagedThreadId)
        {
            return end;
        }

        _observations.Add(new StopwatchObservation(site, _sites[site].Operation, _frame, _position, start, end));
        return _selected.Contains(site) ? _timestamp : end;
    }

    private void SelectGroups(string path)
    {
        var plan = JsonSerializer.Deserialize<Plan>(File.ReadAllText(path));
        if (plan?.Mode != "Observe" || plan.Groups == null || plan.Modules == null || !_modules.SequenceEqual(plan.Modules))
        {
            throw new InvalidDataException("Use an observation from these exact Diagnose binaries. Re-observe after rebuilding.");
        }

        foreach (var group in plan.Groups.Where(g => g.UseShotTime))
        {
            // Selecting only one end of an elapsed interval can mix shot and real time.
            if (group.Links is not { Length: > 0 } || group.Sites == null ||
                !group.Links.SelectMany(l => new[] { l.From, l.To }).ToHashSet().SetEquals(group.Sites))
            {
                throw new InvalidDataException("Select whole observed groups. Edit only UseShotTime, not Sites or Links.");
            }

            foreach (var id in group.Sites)
            {
                if ((uint)id >= _sites.Count || _sites[id].Operation == StopwatchOperation.ElapsedBetween || !_selected.Add(id))
                {
                    throw new InvalidDataException($"Invalid, arithmetic-only or duplicate clock site: {id}.");
                }
            }
        }
        if (!HasPlan)
        {
            throw new InvalidDataException("Set UseShotTime on a reviewed group, or omit REEL_CLOCK_PLAN to observe.");
        }
    }

    private sealed record Site(string? Assembly, string Method, string Offset, string Source, StopwatchOperation Operation);
    private sealed record Plan(string Mode, Guid[] Modules, Selection[] Groups);
    private sealed record Selection(bool UseShotTime, int[] Sites, ClockLink[] Links);
}
