using System;
using System.IO;
using System.Linq;
using Microsoft.Build.Framework;
using Mono.Cecil;
using Mono.Cecil.Cil;

// Compiled by MSBuild only for Recorded and Diagnose. Never load the application
// into the build process or reference this task from a recorded assembly.
public sealed class ClockWeaver : Microsoft.Build.Utilities.Task
{
    [Required] public string HostDir { get; set; }
    [Required] public string StageDir { get; set; }
    [Required] public string Mode { get; set; }

    public override bool Execute()
    {
        Directory.CreateDirectory(StageDir);
        Weave("Everywhere.Core", module =>
        {
            var scroll = module.GetType("Everywhere.Views.ChatMessageItemsControl");
            var callback = scroll.NestedTypes.SelectMany(t => t.Methods)
                .Single(m => m.Name.StartsWith("<RequestStreamingScrollFrame>b__", StringComparison.Ordinal));
            return new[]
            {
                new Site(scroll.Methods.Single(m => m.Name == "UpdateStreamingScroll"), 1, 0),
                new Site(callback, 1, 1)
            };
        });

        Weave("LiveMarkdown.Avalonia", module =>
        {
            var block = module.GetType("LiveMarkdown.Avalonia.MarkdownTextBlock");
            var handler = module.GetType("LiveMarkdown.Avalonia.StreamingTextRevealHandler");
            return new[]
            {
                new Site(block.Methods.Single(m => m.Name == "ApplyRevealUpdate"), 1, 0),
                new Site(block.Methods.Single(m => m.Name == "OnRevealLayoutUpdated"), 1, 0),
                new Site(handler.Methods.Single(m => m.Name == "OnMessage"), 0, 1)
            };
        });

        return true;
    }

    private void Weave(string name, Func<ModuleDefinition, Site[]> select)
    {
        var input = Path.Combine(HostDir, name + ".dll");
        var output = Path.Combine(StageDir, name + ".dll");
        using var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(HostDir);
        resolver.AddSearchDirectory(Path.GetDirectoryName(typeof(object).Assembly.Location));
        var symbols = File.Exists(Path.ChangeExtension(input, ".pdb"));
        using var module = ModuleDefinition.ReadModule(input, new ReaderParameters
        {
            AssemblyResolver = resolver,
            ReadSymbols = symbols
        });
        if (module.Assembly.Name.Name != name || module.Assembly.Name.HasPublicKey ||
            (module.Attributes & ModuleAttributes.ILOnly) == 0 || module.GetType("Reel.Experiments.ReelShotClock") != null ||
            module.GetType("Reel.Experiments.StopwatchProbe") != null)
        {
            throw new InvalidOperationException("Expected the original unsigned IL assembly: " + input);
        }

        if (Mode == "Diagnose")
        {
            Probe(module);
        }
        else if (Mode == "Recorded")
        {
            Redirect(module, select(module));
        }
        else
        {
            throw new InvalidOperationException("Unknown clock mode: " + Mode);
        }

        module.Mvid = Guid.NewGuid();
        module.Write(output, new WriterParameters { WriteSymbols = symbols });
    }

    private void Redirect(ModuleDefinition module, Site[] sites)
    {
        var (getTimestamp, getElapsedTime) = AddClock(module);
        foreach (var site in sites)
        {
            var reads = 0;
            var elapsed = 0;
            foreach (var op in site.Method.Body.Instructions)
            {
                if (op.OpCode != OpCodes.Call || !(op.Operand is MethodReference method))
                {
                    continue;
                }

                // Only reads of 'now' change. Subtraction of two existing timestamps
                // and unrelated work such as parsing delays must remain untouched.
                switch (method.FullName)
                {
                    case "System.Int64 System.Diagnostics.Stopwatch::GetTimestamp()":
                        op.Operand = getTimestamp;
                        reads++;
                        break;
                    case "System.TimeSpan System.Diagnostics.Stopwatch::GetElapsedTime(System.Int64)":
                        op.Operand = getElapsedTime;
                        elapsed++;
                        break;
                }
            }

            if (reads != site.Reads || elapsed != site.Elapsed)
            {
                throw new InvalidOperationException($"Unexpected timing calls in {site.Method.FullName}: now={reads}, elapsed={elapsed}.");
            }

            Log.LogMessage(MessageImportance.High, $"Reel: {site.Method.DeclaringType.FullName}.{site.Method.Name}: now={reads}, elapsed={elapsed}");
        }
    }

    // Blind pass: no dependency on the playback allowlist. A same-signature proxy
    // keeps branch targets, exception regions and the caller's stack shape intact.
    private void Probe(ModuleDefinition module)
    {
        var methods = module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody).ToArray();
        var probe = new TypeDefinition("Reel.Experiments", "StopwatchProbe",
            TypeAttributes.NotPublic | TypeAttributes.Abstract | TypeAttributes.Sealed, module.TypeSystem.Object);
        module.Types.Add(probe);
        var callback = typeof(Func<int, long, long, long>);
        var read = new FieldDefinition("Read", FieldAttributes.Static | FieldAttributes.Public, module.ImportReference(callback));
        probe.Fields.Add(read);
        var invoke = module.ImportReference(callback.GetMethod("Invoke"));
        var now = module.ImportReference(typeof(System.Diagnostics.Stopwatch).GetMethod("GetTimestamp"));
        var elapsed = module.ImportReference(typeof(System.Diagnostics.Stopwatch)
            .GetMethod("GetElapsedTime", new[] { typeof(long), typeof(long) }));
        var catalog = new System.Collections.Generic.List<string>();
        foreach (var method in methods)
        {
            foreach (var op in method.Body.Instructions)
            {
                if (op.OpCode != OpCodes.Call || !(op.Operand is MethodReference target) ||
                    target.DeclaringType.FullName != "System.Diagnostics.Stopwatch")
                {
                    continue;
                }

                var args = target.Parameters.Count;
                if (target.FullName != now.FullName && target.FullName != elapsed.FullName &&
                    target.FullName != "System.TimeSpan System.Diagnostics.Stopwatch::GetElapsedTime(System.Int64)")
                {
                    continue;
                }

                var id = catalog.Count;
                var point = method.DebugInformation.SequencePoints.LastOrDefault(p => !p.IsHidden && p.Offset <= op.Offset);
                var source = point == null ? "" : Path.GetFileName(point.Document.Url) + ":" + point.StartLine;
                catalog.Add($"{args}\t{method.FullName}\tIL_{op.Offset:x4}\t{source}");
                var proxy = new MethodDefinition("Site" + id, MethodAttributes.Static | MethodAttributes.Assembly, target.ReturnType);
                probe.Methods.Add(proxy);
                foreach (var parameter in target.Parameters)
                {
                    proxy.Parameters.Add(new ParameterDefinition(parameter.ParameterType));
                }

                var il = proxy.Body.GetILProcessor();
                var observed = il.Create(OpCodes.Nop);
                il.Emit(OpCodes.Ldsfld, read);
                il.Emit(OpCodes.Dup);
                il.Emit(OpCodes.Brtrue_S, observed);
                // The host may run these methods during initialization or shutdown.
                il.Emit(OpCodes.Pop);
                foreach (var parameter in proxy.Parameters)
                {
                    il.Emit(OpCodes.Ldarg, parameter);
                }
                il.Emit(OpCodes.Call, target);
                il.Emit(OpCodes.Ret);

                il.Append(observed);
                il.Emit(OpCodes.Ldc_I4, id);
                il.Emit(args == 0 ? OpCodes.Ldc_I4_0 : OpCodes.Ldarg_0);
                if (args == 0)
                {
                    il.Emit(OpCodes.Conv_I8);
                }
                if (args == 2)
                {
                    il.Emit(OpCodes.Ldarg_1);
                }
                else
                {
                    il.Emit(OpCodes.Call, now);
                }
                il.Emit(OpCodes.Callvirt, invoke);
                if (args != 0)
                {
                    // Compute elapsed with the sampled end, excluding observer overhead.
                    var end = new VariableDefinition(module.TypeSystem.Int64);
                    proxy.Body.Variables.Add(end);
                    il.Emit(OpCodes.Stloc, end);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldloc, end);
                    il.Emit(OpCodes.Call, elapsed);
                }
                il.Emit(OpCodes.Ret);
                op.Operand = proxy;
            }
        }

        probe.Fields.Add(new FieldDefinition("Catalog",
            FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal | FieldAttributes.HasDefault,
            module.TypeSystem.String) { Constant = string.Join("\n", catalog) });
        Log.LogMessage(MessageImportance.High, $"Reel: {module.Name}: observing {catalog.Count} stopwatch sites.");
    }

    private static (MethodDefinition, MethodDefinition) AddClock(ModuleDefinition module)
    {
        // The recorder sets this field before opening the window. Each assembly gets
        // its own counter in the host; no new runtime assembly dependency or global hook.
        var clock = new TypeDefinition("Reel.Experiments", "ReelShotClock",
            TypeAttributes.NotPublic | TypeAttributes.Abstract | TypeAttributes.Sealed, module.TypeSystem.Object);
        module.Types.Add(clock);
        var read = new FieldDefinition("Read", FieldAttributes.Static | FieldAttributes.Public,
            module.ImportReference(typeof(Func<long>)));
        clock.Fields.Add(read);

        const MethodAttributes flags = MethodAttributes.Static | MethodAttributes.Assembly;
        var now = new MethodDefinition("GetTimestamp", flags, module.TypeSystem.Int64);
        clock.Methods.Add(now);
        var il = now.Body.GetILProcessor();
        il.Emit(OpCodes.Ldsfld, read);
        il.Emit(OpCodes.Callvirt, module.ImportReference(typeof(Func<long>).GetMethod("Invoke")));
        il.Emit(OpCodes.Ret);

        var elapsed = new MethodDefinition("GetElapsedTime", flags, module.ImportReference(typeof(TimeSpan)));
        elapsed.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int64));
        clock.Methods.Add(elapsed);
        il = elapsed.Body.GetILProcessor();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, now);
        il.Emit(OpCodes.Call, module.ImportReference(typeof(System.Diagnostics.Stopwatch)
            .GetMethod("GetElapsedTime", new[] { typeof(long), typeof(long) })));
        il.Emit(OpCodes.Ret);
        return (now, elapsed);
    }

    private sealed class Site
    {
        public MethodDefinition Method { get; }
        public int Reads { get; }
        public int Elapsed { get; }

        public Site(MethodDefinition method, int reads, int elapsed)
        {
            Method = method;
            Reads = reads;
            Elapsed = elapsed;
        }
    }
}
