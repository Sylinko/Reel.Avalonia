# Security policy

Please **do not open a public issue or pull request** for a suspected vulnerability. Email [contact@sylinko.com](mailto:contact@sylinko.com) or, if available, [submit a private report on GitHub](https://github.com/Sylinko/Reel.Avalonia/security/advisories/new).

Include the affected Reel package or sample, version or commit, host environment, potential impact and minimal steps using synthetic data. For FFmpeg issues, specify CLI or Native and the runtime version. Do not send credentials, private recordings, contact sheets or input tracks.

Examples include writing outside the requested output location, unsafe handling of a saved timeline or media file, and unintended collection of input by the [Desktop sample](../samples/Desktop/README.md). Both the optional input index and event stream can contain pointer positions and button or key events. A contact sheet can expose the same window content as a recording.

---

# 安全政策

如怀疑存在安全漏洞，**请不要公开提交 Issue 或 PR**。请发邮件至 [contact@sylinko.com](mailto:contact@sylinko.com)，或在 GitHub 已启用私密报告功能时[私下提交漏洞报告](https://github.com/Sylinko/Reel.Avalonia/security/advisories/new)。

请说明受影响的 Reel 包或示例、版本或提交号、宿主环境、潜在影响，并提供使用模拟数据的最小复现步骤。涉及 FFmpeg 时，请注明 CLI 或 Native 后端和运行库版本。请勿发送凭据、私人录屏、预览拼图或输入轨迹。

报告范围包括写入指定位置以外的文件、时间线或媒体文件的解析漏洞，以及[桌面示例](../samples/Desktop/README.md)超出预期范围采集输入等问题。可选的输入索引和事件流都可能包含指针坐标、鼠标按钮或键盘事件。预览拼图也可能泄露窗口中的私人内容。
