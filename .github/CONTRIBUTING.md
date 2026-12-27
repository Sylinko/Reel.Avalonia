# Contributing to Reel.Avalonia

## Reproduce a shot

Start with the [setup instructions](../README.md) and the SDK in [global.json](../global.json). From the repository root, run the [window recorder tests](../tests/Reel.Avalonia.Tests/Shots/WindowRecorderTests.cs) without a desktop session or FFmpeg:

```sh
dotnet test tests/Reel.Avalonia.Tests -c Release -f net11.0 --filter FullyQualifiedName~WindowRecorderTests
```

The first test changes a `Border` background from red to blue at frame 6. For a bug report, describe the smallest change that reproduces the problem, what you expected and what you saw. Use synthetic data. Keep recordings, contact sheets, complete timelines and input tracks local. [Report vulnerabilities privately](SECURITY.md).

## Make a change

- Keep the core independent of Headless and FFmpeg. Put capture and clock changes in [Headless](../headless/README.md), and encoder changes in [CLI](../ffmpeg/README.md) or [Native](../ffmpeg-native/README.md). Discuss new dependencies and public API changes before implementation.
- For capture changes, test actual pixels and buffer lifetimes. For timing changes, name the clock and units. Drive the clock or wait for the condition instead of sleeping. A Headless capture does not establish when a desktop frame was presented.
- Keep the library baseline at Avalonia 12.0.0. When changing Avalonia internal access, run the [clock and pixel comparison](../experiments/Scheduling/AccessorCompatibilityTests.cs) on both 12.0.0 and the latest stable host. Set `TestAvaloniaVersion` for the latter.
- Follow [repository conventions](../AGENTS.md). Keep generated output in `artifacts/`. Focus each pull request on one change and list the checks you ran, including any skipped codec or platform tests.

---

# 参与贡献 Reel.Avalonia

## 复现一个镜头

按 [README](../README.md) 准备环境，使用 [global.json](../global.json) 指定的 SDK。在仓库根目录运行上方的命令即可执行[窗口录制测试](../tests/Reel.Avalonia.Tests/Shots/WindowRecorderTests.cs)，无需桌面会话或 FFmpeg。

第一个测试在第 6 帧把 `Border` 的背景从红色改为蓝色。反馈问题时，请说明对示例做哪些最小改动就能复现，以及预期和实际结果。请使用模拟数据，录屏、预览拼图、完整时间线和输入轨迹只保留在本地。如发现安全漏洞，请[私下报告](SECURITY.md)。

## 提交改动

- 核心库不依赖 Headless 或 FFmpeg。采集和时钟逻辑放在 [Headless](../headless/README.md)，编码逻辑放在对应的 [CLI](../ffmpeg/README.md) 或 [Native](../ffmpeg-native/README.md) 后端。新增依赖或改动公共 API 前，请先讨论。
- 改动采集逻辑时，检查实际像素和缓冲区的生命周期。涉及时序时，注明时钟和单位。测试中请推进时钟或等待具体条件，不要靠固定延时。Headless 的采集时间不能证明桌面实际显示该帧的时间。
- 库仍以 Avalonia 12.0.0 为编译基线。改动 Avalonia 内部接口访问时，请在 12.0.0 和最新稳定版宿主上运行[时钟和像素对比测试](../experiments/Scheduling/AccessorCompatibilityTests.cs)。后者通过 `TestAvaloniaVersion` 指定。
- 遵循[仓库规范](../AGENTS.md)，生成文件放在 `artifacts/` 下。每个 PR 聚焦一项改动，列出验证结果，并注明跳过的编解码器或平台测试。
