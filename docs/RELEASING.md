# 构建和发布 Windows 免安装包

仓库保存源代码、说明与测试。给普通用户下载的文件放在 GitHub Releases。下面以 `v1.0.0` 为例。

## 首次上传

可以直接使用下面这组仓库信息。

| 字段 | 建议内容 |
| --- | --- |
| Repository name | `Flashback` |
| Description | Windows 即时重放工具。用快捷键保存过去 5 至 600 秒的桌面画面，支持系统声与麦克风分轨、硬件编码和本地慢放。 |
| Topics | `windows` `instant-replay` `screen-recorder` `csharp` `wpf` `dxgi` `wasapi` `media-foundation` |

在 GitHub 创建空仓库，仓库名可用 `Flashback`。在解压后能直接看到 `README.md`、`src` 和 `.github` 的目录打开 PowerShell。若已克隆已有仓库，可直接把新增文件合入该仓库，跳过初始化和添加远程地址。

```powershell
git init -b main
git add .
git status --short
```

检查待提交清单中有 `.github/workflows/windows.yml`、`.gitignore`、`src/BuildIcon.cs.txt` 和 `docs/images/dashboard.png`，且没有个人配置、录制片段和本地 EXE。确认后再提交并推送到自己的空仓库。

```powershell
git commit -m "Prepare Flashback 1.0.0 for Windows x64"
$remote = Read-Host "请粘贴刚创建的 GitHub 空仓库的 HTTPS 克隆地址"
git remote add origin $remote
git push -u origin main
```

如果使用 GitHub Desktop，也可以将解压后的工程目录作为本地仓库添加。提交前检查点号开头的文件和目录是否都在待提交列表中。

## 取得免安装包

**通过 GitHub Actions 构建**

[Windows x64 工作流](../.github/workflows/windows.yml)会在推送、拉取请求或手动触发时编译程序，验证 x64 文件头、内嵌资源和缓存逻辑。手动运行时可选 `media_tests`。完整媒体测试依赖编解码器，发布前建议在目标 Windows 电脑上再运行一次。

在目标提交对应的成功构建中下载 `Flashback-1.0.0-win-x64-bundle`，解开外层压缩包。里面的免安装 ZIP 与 `.sha256` 文件是一对。工作流只有读取仓库内容的权限，不创建标签或公开发布。

**在本机打包**

在 Windows x64 的 PowerShell 7 中，从仓库根目录运行以下命令。

```powershell
.\tests\run-buffer-tests.cmd
.\tests\run-tests.cmd
.\scripts\Build-Portable.ps1
```

每一步成功后再继续。产物位于 `dist`。打包脚本从程序集读取版本号，自动生成 ZIP 和同名校验文件。若本机禁止执行 PowerShell 脚本，可使用上面的 Actions 产物，或直接用 `src\build.cmd` 编译程序。后续版本请同步检查程序集版本、使用说明和更新记录。

## 发布前检查

- [ ] 确认提交与版本一致。打开免安装 ZIP，根目录应只有 `Flashback.exe` 和 `使用说明.txt`。
- [ ] 在一台 Windows 电脑上验证开始缓存、保存、继续缓存、停止及托盘退出。用测试素材检查系统声音、麦克风及双路模式。
- [ ] 对比下方输出的哈希值和同一批次 `.sha256` 文件的首列。重新构建后请使用新生成的校验文件。
- [ ] 从目标提交创建 `v1.0.0` 标签和 Release 草稿，标题可用 **闪回 Flashback 1.0.0 · Windows x64**。从[版本记录](../CHANGELOG.md)摘取说明，列出已知限制和签名状态。
- [ ] 将免安装 ZIP 与对应的 `.sha256` 附加到草稿，确认可见性和内容后再发布。GitHub 自动生成的源码包供开发者使用。

```powershell
Get-FileHash -Algorithm SHA256 .\dist\Flashback-1.0.0-win-x64.zip
Get-Content .\dist\Flashback-1.0.0-win-x64.zip.sha256
```
