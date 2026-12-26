# JSON 编辑器插件测试报告

日期：2026-12-18  
环境：Windows，.NET SDK 11.0.101，`XTools.Contracts` 3.2.0，Avalonia 12.2.1，FluentAvalonia 3.1.0（探针/宿主提供）

## 交付物

  路径   内容  
 --- --- 
  `Json/`   插件源码、清单、图标、README、本报告  
  `tools/JsonProbe/`   独立断言探针（清单/服务/无头 UI/可回收加载上下文）  
  `_smoke/json-editor/`   可安装暂存包  

暂存包文件（白名单核验）：

```
README.md
Json.deps.json
Json.dll
icon.png
plugin.json
```

未包含 `XTools.Contracts`、`Avalonia*`、`FluentAvalonia*`、`SkiaSharp*`、`HarfBuzzSharp*`、PDB、runtimeconfig 或 `JsonProbe`。

## 实际执行的构建与探针

从工作区根目录执行：

```powershell
dotnet build .\Json\Json.csproj -c Release -t:Rebuild
# 0 个警告，0 个错误

dotnet run --project .\tools\JsonProbe\JsonProbe.csproj -c Release
```

探针退出码 0，全部通过：

```text
[PASS] collectible reload and assembly reclamation
[PASS] manifest deserialization and entry contract
[PASS] json formatter core cases and roundtrips
[PASS] json formatter errors and position mapping
[PASS] json formatter limits and cancellation
[PASS] json tree lazy pages and duplicate keys
[PASS] json input extraction
[PASS] ui layout, debounce, copy and clear
[PASS] ui error locator and recovery
[PASS] ui tree view and document lifetime
[PASS] ui undo native key binding
[PASS] ui manual threshold and too-large guard
[PASS] ui shortcuts, collapse and rapid switching
[PASS] ui disposal discards stale callbacks
[PASS] ui tree load more paging
JsonProbe: ALL TESTS PASSED
```

## 验收用例核对（决策文档第 05 节）

  用例   实测结果   覆盖位置  
 --- --- --- 
  `json {"a":[1,true,null],"b":{}}`   初始原文提取为 `{"a":[...],"b":{}}`；默认两空格格式化输出正确；压缩等于去前缀原文；树可展开数组三项并显示空对象 `{}`   探针核心/树/UI/宿主冒烟  
  `{ "a":1e+20, "a":9007199254740993 }`   压缩为 `{"a":1e+20,"a":9007199254740993}`；格式化保留两项重复 `a` 与原始数值字面量，树中按顺序列出两个 `a`   探针核心/树  
  `{"文":"a  b,\"x\"","k":"\u4e2d"}`   字符串内双空格、引号转义、Unicode 转义写法原样保留；格式化后再压缩与直接压缩一致   探针核心/树  
  `{"中":1,}`、`[1`、两个根值   分别识别为尾随逗号/不完整/多根值；结构化错误含一基行列与 UTF-16 偏移；点击底部错误位置聚焦并选中错误字符；修复后恢复有效与复制   探针错误/UI  
  `json false`、`[]`、空输入   分别带入 `false`、输出空数组、空状态显示示例占位但不产生结果且复制禁用   探针输入/核心/UI  
  129 层嵌套、2 MiB 加 1 字节   128 层通过、129 层以 `MaxDepth` 有界拒绝；2 MiB 恰好允许、2 MiB+1 与多字节超限以 `TooLargeInput` 拒绝，之后仍可编辑恢复   探针错误/边界/UI  
  快速切换合法、非法、合法并退出   仅最后版本结果被应用；退出/快速释放后旧回调被丢弃、旧文档先解绑树再释放、无异常   探针 UI 快速切换/释放  
  格式化再压缩等于直接压缩   核心、空白、重复键、转义、容器、随机多组输入均断言通过   探针核心/树  
  256 KiB 手动阈值 / 8 MiB 格式化上限   超过 256 KiB 不自动处理、关闭树、需按钮手动执行；格式化超过 8 MiB 中断并提示压缩，压缩路径仍可用   探针边界/UI  
  树分页与加载更多   每页最多 200 项；450 项数组首屏渲染 200 项+“加载更多”，连续加载至 450 项后按钮消失   探针树/UI  
  撤销   无头键盘输入后 Ctrl+Z 撤销回空文本   探针 UI 撤销  
  错误位置换算   CRLF、中文、emoji 同行/跨行、文件尾错误均验证偏移与一基列号；文件尾允许定位到末尾   探针错误/UI  

## 宿主冒烟与界面核验

使用宿主 `XTools/src/XTools/bin/Release/net11.0/win-x64/XTools.exe --plugin-smoke <暂存包> <报告>`，隔离 `XTOOLS_DATA_DIR` 为临时目录：

- 安装：输出“扩展已安装”。
- 布局：输出“布局：挂载并更新成功”。
- 卸载：输出“卸载：已请求卸载加载上下文”。
- 截图核验（临时目录）：
  - 深色主题有效 JSON：左右等宽卡片、格式化/压缩/复制结果/清空、文本/树切换、收起按钮、底部 `UTF-8：26 B` 与成功状态均正常。
  - 浅色主题尾随逗号错误：复制按钮禁用、错误提示与底部可点击“第 1 行，第 8 列”正常，右侧显示错误说明。
  - 无头渲染另核验树视图（展开数组三项、空对象 `{}`、类型徽标与摘要、浅/深配色）。

## 可卸载与重载核验

- 探针用 3 个独立的可回收 `AssemblyLoadContext` 依次加载插件程序集、初始化、创建并释放布局、执行 180 ms 防抖后的后台校验与预览、解绑并释放解析文档、卸载上下文；最终 3 个上下文全部被 GC 回收。
- 命令键双向一致：清单 `edit` 与 `GetHandlers()` 键完全一致，处理器实现 `IUiCommandHandler` 且未实现其他命令接口；清单生命周期与入口类型/构造函数/接口检查通过。
- 宿主 `--plugin-smoke` 每轮重新启动进程并重复安装/挂载/禁用卸载，报告中的卸载结果为“已请求卸载加载上下文”。宿主将真实回收结论异步写回扩展信息，冒烟报告不等待该异步结果。

## 未在真实桌面环境中手工验证的项及原因

- 真实桌面中逐键点击、系统剪贴板写入后的外部粘贴效果：自动化在无头 Avalonia 环境中用合成事件验证了按钮、快捷键、错误跳转、撤销、复制动作（`CommandAction.CopyText` 内容），未在真实桌面粘贴到外部应用。
- 宿主扩展管理页“禁用/重载/启用”按钮的完整人工流程：探针验证了可回收上下文重载 3 轮与资源释放；宿主冒烟验证了安装、命令加载、布局挂载、禁用/卸载请求。宿主异步回收完成状态与真实挂载窗口后的程序集回收未在冒烟输出中单独读取（无头环境中宿主自带的 XAML 探针在挂载窗口后同样会保留 Avalonia 视觉缓存，故未用无头挂载结果替代真实回收结论）。
- 125% 实际 DPI 缩放：界面全部使用 DIP，760 DIP 窄屏与收起/展开在无头环境验证；未在 125% 真实桌面逐像素截图复核。
- 超过 256 KiB 的大文本在真实 TextBox 中的桌面滚动/排版流畅度：逻辑与阈值在无头未挂载窗口验证；超长单行文本挂载排版在无头渲染器中极慢，未做性能基准。
