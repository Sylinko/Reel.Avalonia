# Reel.Avalonia

Reel.Avalonia is a C# library in development for recording Avalonia UI interactions. A shot lives next to the code that sets up the window, supplies data and drives the interaction.

## Run the first shot

Use the .NET SDK specified in [global.json](global.json). From the repository root:

```sh
dotnet test tests/Reel.Avalonia.Tests -f net11.0 --filter FullyQualifiedName~MovingTileTests
```

[MovingTileTests](tests/Reel.Avalonia.Tests/Shots/MovingTileTests.cs) draws a white tile on the left half of a black window, then moves it to the right. It checks both frames **after** the second draw so an overwritten first frame fails the test. The [test host](tests/Reel.Avalonia.Tests/TestApplication.cs) uses Avalonia Headless with Skia and needs no visible window.

This is a reference shot using Avalonia's own capture API. The recording API and video encoder are not implemented yet.

## Build and verify

The library targets Avalonia 12.0.0 on .NET 8, 10 and 11. Install all three runtimes to run the full test suite.

```sh
dotnet restore Reel.Avalonia.slnx
dotnet build Reel.Avalonia.slnx -c Release --no-restore
dotnet test Reel.Avalonia.slnx -c Release --no-build
dotnet pack src/Reel.Avalonia.csproj -c Release --no-build -o artifacts/packages
```

CI checks two Avalonia hosts: 12.0.0 and the latest stable version from NuGet. Reproduce the second run with a specific host version, for example:

```sh
dotnet test tests/Reel.Avalonia.Tests -c Release -p:TestAvaloniaVersion=12.2.2
```

This changes only the test host dependencies. The [library project](src/Reel.Avalonia.csproj) references Avalonia only. The test host owns the renderer and test framework dependencies. Package versions live in [Directory.Packages.props](Directory.Packages.props).

[Contributing guidelines](AGENTS.md) · [MIT license](LICENSE)
