# XTools.Plugins

This repository contains the plugin library for [XTools](https://github.com/yiszza/XTools).

## AwAUI 实验分支

在 Windows x64 上使用 .NET 11 SDK 和 PowerShell 7。本分支通过 NuGet 包引用 XTools.Contracts 2.0.0，界面依赖 AwAUI 0.3.25；构建插件本身不再需要宿主源码。契约和布局示例见同级宿主仓库的 `xtools-plugins-dev.md`。

运行本地验收前，将宿主仓库放在同级的 `XTools` 目录并切换到 `experiment/awaui`；宿主探针会引用该仓库中的 XTools.Core。

图标库依赖 IconPacks 源码。优先使用同级 `IconPacks/src/IconPacks.Tags/IconPacks.Tags.csproj`，也可以通过环境变量 `IconPacksTagsProject` 指定该项目的绝对路径。

## 本地验收

```powershell
pwsh -NoProfile -File .\tools\test-plugins.ps1
```

设置环境变量 `XTOOLS_PREVIEW_DIR` 为本地目录后，宿主探针还会导出各界面命令和设置页的深浅色 PNG 预览。

脚本在 `.tmp/acceptance-<id>/` 中生成 Release 包和日志，不写入商店。每个包都通过宿主的 `PluginManager` 检查命令注册、界面挂载、禁用、启用、重载、同版本重装、卸载和程序集回收。脚本还会执行各插件的交互测试与 SystemTools 单元测试。取色测试会短暂显示覆盖窗口。

- 加上 `-LiveDiagnostics` 可查询本机 PulseIndex 服务和显示器亮度。需已安装 PulseIndex。索引插件会尝试启动已有服务，验收时先等待索引就绪，超时记为失败。此选项不会写入亮度。
- 如果 VSTest 无法连接 testhost，可用 `-XunitConsole` 指定 xUnit v2 的 `xunit.console.dll`。例如，安装 xunit.runner.console 2.9.3 后运行下面的命令。

```powershell
pwsh -NoProfile -File .\tools\test-plugins.ps1 -LiveDiagnostics -XunitConsole "$HOME\.nuget\packages\xunit.runner.console\2.9.3\tools\net6.0\xunit.console.dll"
```

单独打包时指定本地输出目录。省略 `-RepositoryRoot` 会进入商店发布流程。

```powershell
pwsh -NoProfile -File .\tools\publish-plugins.ps1 -RepositoryRoot .\.tmp\local
```
