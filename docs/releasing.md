# Release Reel.Avalonia

One tag produces four NuGet packages and their four symbol packages. The [CI workflow](../.github/workflows/ci.yml) builds and tests them. Only the [publisher](../.github/workflows/nuget-publish.yml) can request a NuGet credential, and it runs only for a **published GitHub Release** in `Sylinko/Reel.Avalonia`. Pushing a tag, opening a PR or manually running CI does not publish.

## Rehearse locally

Use PowerShell 7.2+, the [pinned SDK](../global.json) and .NET 8, 10 and 11 runtimes. The CLI integration tests need `ffmpeg` and `ffprobe` on PATH. Windows x64 exercises the native test runtime. Run from the repository root:

```powershell
$version = ./eng/pack.ps1 -Tag v0.1.0-preview.1
$feed = Join-Path $PWD "artifacts/packages/$version"
Get-ChildItem $feed
dotnet test Reel.Avalonia.slnx -c Release --no-build
```

The tag here is an example, not a Git operation. Choose a fresh prerelease number for each different build you intend to install. NuGet can reuse an already cached package with the same identity. Omit `-Tag` for a development build with the version in [Package.props](../eng/Package.props).

The [pack script](../eng/pack.ps1) sets the same version for the build and pack steps. It checks the README, icon, license file, three target frameworks, XML docs, portable PDBs, internal dependency versions and Avalonia baseline. The four packages contain no native FFmpeg binaries. Keep the output directory together as a local feed, including the transitive dependencies.

### Exercise the packages as a caller

CI uses two hosts. It runs the solution against the 12.0.0 project references, then installs only Headless and Native into the test project on the latest stable host. Core and CLI must arrive transitively. To reproduce that second step with a specific host:

```powershell
$hostVersion = '12.2.2'
dotnet restore tests/Reel.Avalonia.Tests -p:TestAvaloniaVersion=$hostVersion
if ($LASTEXITCODE) { throw 'Host restore failed' }
dotnet test tests/Reel.Avalonia.Tests -c Release -p:TestAvaloniaVersion=$hostVersion `
  -p:ReelPackageVersion=$version "-p:RestoreSources=$feed" --artifacts-path artifacts/package-tests
```

The first restore caches the host and test dependencies. The second restore can then resolve Reel from the local feed alone. For a hosted rehearsal without credentials, use **Actions → CI → Run workflow** and provide the proposed tag. Download the `nuget` artifact to inspect the results.

## Configure the publisher once

1. Confirm the GitHub repository is `Sylinko/Reel.Avalonia` and that the publishing account can manage all four package IDs. Before the first release, check their availability and any reserved prefixes.
2. Create a GitHub environment named **nuget**. Restrict deployments to release tags and enable a required reviewer where available. Add the environment secret **NUGET_USER** with the NuGet account username of the person creating the policy, not an email, an organization name or an API key.
3. In that account's [NuGet Trusted Publishing](https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing) settings, use these exact identifiers:

   | Policy field | Value |
   | --- | --- |
   | Repository owner | `Sylinko` |
   | Repository | `Reel.Avalonia` |
   | Workflow file | `nuget-publish.yml` |
   | Environment | `nuget` |

   The workflow filename belongs to the job using [NuGet/login](https://github.com/NuGet/login), not the reusable CI workflow. Do not include the directory.
4. Select the intended NuGet package owner and a [scope](https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing#select-scopes) that allows **new packages as well as new versions**. Cover `Reel.Avalonia`, `Reel.Avalonia.Headless`, `Reel.Avalonia.FFmpeg` and `Reel.Avalonia.FFmpeg.Native`. If using a single prefix glob, `Reel.Avalonia*` covers all four; `Reel.Avalonia.*` misses the core package. Check the policy's activation window before the first publish.

## Publish and verify

1. Review the release commit, including the workflows. Create the GitHub Release from that commit. Use a three-part tag like `v0.1.0` or `v0.1.0-preview.1`. The leading lowercase `v` is optional. Do not use build metadata or zero-padded numbers. A prerelease needs a suffix in the **tag**; the GitHub checkbox alone does not change NuGet's version.
2. Add release notes, including any API migrations and runtime requirements. All four packages link back to these notes. Publish the Release and inspect the verification job before approving the environment.
3. The publisher downloads the exact tested artifact without checking out or rebuilding the repository. It checks all eight files before obtaining an OIDC credential, then pushes the core, Headless, FFmpeg and FFmpeg.Native in that order. Keep each [symbol package](https://learn.microsoft.com/en-us/nuget/create-packages/symbol-packages-snupkg) next to its primary package.
4. After indexing, check all four package pages, the version, links, rendering and symbols. In a clean host, install Headless plus one backend from NuGet and record a short take.

### Recover a partial publish

NuGet publication is not atomic. If the feed or login failed, inspect which versions are present. If the packages are correct, fix the environment or policy and **rerun the failed job** using the same artifact. The push skips existing versions. Verify symbols separately if the primary upload succeeded but the symbol upload failed. If any published file is wrong, use a new tag and release the complete set again. Never move a published tag or try to replace its binaries.
