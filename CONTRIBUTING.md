# 参与闪回的开发

问题反馈、兼容性记录和改进建议都可以通过 Issues 提交。涉及私密录屏或意外采集的问题，请先看[安全与隐私说明](SECURITY.md)。

## 本地构建

使用 Windows x64 和 .NET Framework 4.8。项目采用 C# 5、WPF 以及 Windows 原生媒体接口。所有命令都在仓库根目录运行。

```powershell
.\src\build.cmd
.\tests\run-buffer-tests.cmd
.\tests\run-tests.cmd
```

| 命令 | 验证什么 | 需要什么 |
| --- | --- | --- |
| `src\build.cmd` | 编译图标生成器，将 XAML 和图标嵌入 `src\Flashback.exe` | 框架自带的 64 位 C# 编译器、WPF |
| `tests\run-buffer-tests.cmd` | 空缓存、丢弃无关键帧数据、时间边界、保存快照、内存计数和音频限幅 | .NET Framework，无需采集设备 |
| `tests\run-tests.cmd` | 编码合成画面，生成五组 MP4，再逐轨解码检查 | Windows Media Foundation、H.264 和 AAC 编解码器 |

最后一项的输出保存在 `tests\results-…`。按文件名顺序，`test0.mp4` 至 `test4.mp4` 应分别有 3、1、2、1、0 条 AAC 音轨，并各有 1 条视频轨。检查控制台中的 `streams`、`AAC` 和 `failed`，确认每个样片都能解码。通过合成测试后，涉及采集、快捷键或托盘的改动仍需在交互式桌面验证。

## 从哪里开始改

| 工作范围 | 源文件 |
| --- | --- |
| 窗口、快捷键与托盘 | [App.cs](src/App.cs)、[Main.xaml](src/Main.xaml) |
| 片段库、预览与设置 | [Dashboard.cs](src/Dashboard.cs)、[Options.cs](src/Options.cs) |
| 环形缓存、关键帧与录制线程 | [Model.cs](src/Model.cs)、[Recorder.cs](src/Recorder.cs) |
| 桌面采集、像素转换与音频 | [Desktop.cs](src/Desktop.cs)、[Audio.cs](src/Audio.cs) |
| 编码和封装 | [Video.cs](src/Video.cs)、[Mp4.cs](src/Mp4.cs) |

`src\build.cmd` 会编译 `src` 目录中的全部 `.cs` 文件。请把测试入口放在 `tests` 下，避免多个 `Main` 方法冲突。`src\BuildIcon.cs.txt` 是生成图标的源码，需要随仓库保留。

## 提交变更

- 一次改动聚焦一个问题。在 PR 中说明复现步骤、改动原因和验证结果，未覆盖的设备或场景也请写明。
- 调整界面时，检查常用显示缩放比例和窄窗口。截图请使用示例目录、合成素材和无个人信息的设备名。
- 修改时间戳、关键帧或音轨处理时，检查缓存刚开始、恰好满、滚动覆盖和保存后继续缓存四种状态。
- 提交前运行 `git diff --cached --stat`，检查是否混入个人设置、测试样片、密钥或本地生成的程序。

仓库目前未指定开源许可证。提交前，请确认你有权分享所提交的代码、图像与其他材料。
