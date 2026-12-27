# Reel.Avalonia Agent Guidelines

[README.md](README.md) contains the build, test and packaging commands. Start with
[WindowRecorderTests](tests/Reel.Avalonia.Tests/Shots/WindowRecorderTests.cs) for the public API.
For a first standalone recording, run [Daylight](samples/Daylight/README.md). For the real chat shot, use [samples/Everywhere](samples/Everywhere/README.md) rather than the clock probes.
For [shot review](README.md#check-the-cut), read `Review.Status` and `Findings` alongside the contact sheet. `NotChecked` means no motion requirement was set.

## Source of Truth and Change Discipline

- A discussion or design review is not authorization to change the repository. Inspect the current implementation, callers, tests and working tree before editing.
- Prefer the simplest approach that preserves actual behavior and ownership. Ask before deviating from the agreed public contract or introducing a new dependency. Keep versions in `Directory.Packages.props`.
- Remove obsolete compatibility layers only when no real caller, public API or persisted format depends on them.
- Keep one-off probes, recordings and local output out of commits. Use `artifacts/` for generated files.

## Library and Recording Boundaries

- Compile the library against Avalonia `12.0.0`. Check only two hosts: `12.0.0` (default) and the latest stable release (`TestAvaloniaVersion`). Newer demos and compatibility runs must not raise the library dependency floor.
- Keep `src` independent of Headless and FFmpeg. `headless` owns window attachment, capture and clock control; `ffmpeg` implements an optional output. Both reference the core, never each other.
- Write shots as ordinary C# using the host application's own controls, data and interaction code. NUnit is a convenient host for examples, not a requirement for callers.
- When a caller needs to change one stage, preserve the other stages. Keep file publication reusable independently of a codec, and saved review plans usable without the original recorder. See [video output](ffmpeg/README.md) and [clock selection](headless/README.md#choose-which-clock-a-delay-uses).
- Keep the public recording API independent of a particular renderer, windowing environment and encoder. Keep backend-specific hooks near the code that needs them. Prefer public Avalonia APIs; isolate and test any necessary access to internals.
- Keep Avalonia internal access in `headless/Internals`. Use the private build generator for internal APIs and `UnsafeAccessor` for stable private fields. Check changes against the [clock and pixel comparison](experiments/Scheduling/AccessorCompatibilityTests.cs) on both hosts.
- Distinguish a render request, a captured frame and a presented frame. State which event a timestamp measures, the clock and its units. Do not infer source timing from output frame numbers.
- Make ownership of pixel buffers explicit across threads and asynchronous work. Document when memory can be reused, how pending work completes and who disposes resources.
- Validate inputs at public, native and serialization boundaries. Within trusted, nullable-enabled code, prefer type contracts to repeated defensive checks. Do not add production entry points solely for tests.

## C# Style and Type Layout

- Follow the relevant sections of `.editorconfig` and nearby code. Use standard .NET naming and acronym capitalization. Use `var` for local declarations.
- Give Boolean members, locals and parameters semantic prefixes such as `Is`, `Has`, `Can` or `Should`. Preserve framework conventions such as `Dispose(bool disposing)`. Use underscore-prefixed private fields, e.g. `_isDisposed`.
- Keep non-constant fields private. Normally order properties, events, fields, then methods. Put private nested types last. Do not reorder unrelated code.
- Prefer guard clauses over unnecessary nesting. Use expression bodies only when the complete member fits readably on one line. Keep simple calls and declarations on one line when readable.
- Avoid unused positional record parameters: they participate in equality, hashing and formatting. Split types only when it clarifies ownership or navigation.
- Await asynchronous work or give it an explicit lifetime owner. Do not discard a task with `_ = DoAsync()`.
- Prefer flow checks and nullable annotations such as `NotNullWhen` and `MemberNotNull` to null-forgiving operators.

## Comments and Documentation

- Write code comments, XML documentation and technical specifications in English. Use multiline XML summaries on public APIs and `<inheritdoc />` where the inherited contract suffices.
- Preserve useful comments. Explain non-obvious lifetime rules, thread affinity, state transitions and performance tradeoffs.
- Link to runnable examples instead of maintaining duplicate snippets. Distinguish implemented behavior from proposed APIs.

## Tests and Verification

- Keep tests that protect a real contract, reproduce a bug or serve as executable examples. Name them `Action_WhenCondition_ExpectedResult`. Avoid arbitrary sleeps; wait for the actual condition or drive the relevant clock.
- Check observable output. For capture changes, verify pixels and frame lifetimes, not only that a bitmap exists. Verify timing, ordering and dropped frames when those contracts are affected.
- Run the relevant tests and build affected targets. Check package contents and dependencies for packaging changes. When the solution is open in Rider, also inspect changed files with Rider MCP.
- Keep the brand assets in `img/`; regenerate the Daylight preview from its shot, not from a mockup.
- Report the scope of verification precisely. A headless test does not establish desktop presentation or encoder behavior.
