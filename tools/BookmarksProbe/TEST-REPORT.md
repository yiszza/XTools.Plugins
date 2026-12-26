# 网页快开与书签（bookmarks）测试报告

日期：2026-12-18　环境：Windows / .NET SDK 11.0.101 / Avalonia 12.2.1 / FluentAvaloniaUI 3.1.0 / XTools.Contracts 3.2.0

## 1. 新增与改动路径

| 类别 | 路径 |
| --- | --- |
| 插件源码 | `Bookmarks/`：`Bookmarks.csproj`、`plugin.json`、`icon.png`、`README.md`、`BookmarksPlugin.cs`、`Services/UrlPolicy.cs`、`Services/BookmarkModels.cs`、`Services/BookmarkStore.cs`、`Services/ChromiumReader.cs`、`Services/BookmarkInputParser.cs`、`Services/BookmarkSearch.cs`、`Services/BookmarkActivator.cs`、`Views/BookmarksPalette.cs`、`Views/BookmarksLayout.cs` |
| 探针与测试报告 | `tools/BookmarksProbe/`：`BookmarksProbe.csproj`、`Program.cs`、`Fixtures.cs`、`PolicyAndReaderTests.cs`、`StoreTests.cs`、`UiTests.cs`、`TEST-REPORT.md`、`screenshots/*.png` |
| 可安装插件包 | `_smoke/bookmarks/`：`plugin.json`、`Bookmarks.dll`、`Bookmarks.deps.json`、`icon.png`、`README.md`（白名单暂存，无宿主共享程序集、无 PDB/runtimeconfig/探针） |

未修改宿主、共享协议、其他插件或商店仓库源码。所有自动测试使用临时目录、自行生成的 Chromium JSON 和模拟宿主/文件选择器替身，未读取真实浏览器档案或修改真实用户数据。

## 2. 实际执行的构建与测试

### 2.1 Release 编译

```powershell
dotnet build .\Bookmarks\Bookmarks.csproj -c Release
```

结果：成功，**0 个警告，0 个错误**。

`bin/Release/net11.0/` 仅包含：

- `plugin.json`（2314 B）
- `Bookmarks.dll`（160768 B）
- `Bookmarks.deps.json`（463 B，仅引用插件自身）
- `icon.png`（8727 B，原创 256×256 PNG）
- `README.md`（9313 B）

### 2.2 探针（`tools/BookmarksProbe`）

```powershell
dotnet run --project .\tools\BookmarksProbe\BookmarksProbe.csproj -c Release
```

结果：退出码 **0**，**通过 351 项，失败 0 项**（探针 Release 编译同时为 0 个警告 / 0 个错误）。

覆盖内容：

| 范围 | 自动化检查要点 |
| --- | --- |
| 清单与入口 | `plugin.json` 反序列化、`schemaVersion=1`、`contractVersion=3.2.0`、`id=bookmarks`、入口程序集/类型、版本、PNG 图标、英文 `locales`（插件与两个命令）、`commands` 与 `GetHandlers()` 键双向一致、`find` 为 `IResultsCommandHandler`、`manage` 为 `IUiCommandHandler`、关键字与正则命中/反例、未开启 `matchAnyText`、构造+初始化+GetHandlers < 5 秒、处理器复验完整输入（`google` 返回空、`bmgrx` 返回 null） |
| UrlPolicy | HTTP/HTTPS 绝对地址、主机非空、拒绝用户信息/反斜杠/控制字符/其他协议（含 `file`、`javascript`、`data`）、保留路径/查询/片段大小写、`/A` 与 `/a`、不同查询/片段、默认端口归一化、标题 1–120 字符、别名 `^[a-zA-Z0-9_-]{1,32}$` |
| ChromiumReader | 自行生成的 Chrome/Edge Bookmarks JSON、嵌套中文目录、GUID/节点 ID/目录+规范 URL SHA-256 稳定键、空标题回退域名、非法地址跳过计数、长标题截断、共享读写删除方式读取占用文件、BOM、结构错误、32 MiB / 深度 128 / 5 万节点边界、取消令牌 |
| 书签库、搜索与激活 | 新建 `gh` 与 `go GH` 唯一结果、`Gh` 别名冲突、`go g`/`google`/`bmgr`/无关文本不命中、两份模拟来源合并显示/目录搜索/单独移除后另一份仍在、`/A` `/a` 不同查询片段不合并、旧结果改址或删除后返回 `KeepOpen("书签已变化，请重新搜索")`、导入刷新改址旧结果失效、重启恢复、连续刷新不重复且沿用稳定 ID 使用时间、空快照额外确认、损坏文件保留且拒绝覆盖、未知版本拒绝覆盖、24 并发写入无丢失、同别名并发仅一条成功、写入失败旧快照不变、统计写失败不阻止打开且不声称已保存、日志不含用户原文、搜索排序/置顶/最近/标题/ID/域名/其余字段/上限 12 条、万条书签并发/连续搜索无重复且 < 2 秒、搜索不写数据、查询取消 |
| 测试宿主生命周期 | 从本地文件夹安装 Release 输出：插件 `id=bookmarks`、命令 `[find, manage]`、处理器接口正确；禁用后命令消失（不依赖 GC）且处理器字典释放；**单独核验**可回收 `AssemblyLoadContext` 程序集经 GC 回收；连续 3 轮重载/禁用均通过；Release 输出无宿主共享程序集/PDB/runtimeconfig/探针 |
| 管理面板交互（Avalonia） | 960×500、占位「筛选标题、网址、别名或目录」、实时筛选标题/网址/别名/目录、左列来源与计数、右列标题/域名/别名/置顶/操作、快照时间、空状态「添加网址」「选择浏览器书签文件」、来源页新增/刷新/移除及只影响插件说明、表单保存/取消/别名冲突/就地编辑/确认删除/取消删除/复制网址/打开、置顶切换、导入项只读与「另存为快捷网址」、`收藏网址 <url>` 预填且确认后才保存、导入预览有效数/跳过数/将替换来源、确认前不写入、重复文件替换不重复来源、刷新保留使用时间、截断文件错误与重试、取消导入预览/重试、移除来源保留自建、空快照两次确认、损坏/未知版本提示并阻止保存、日志隐私、释放 < 3 秒/重复释放安全/过期回调不更新界面、125 条分页显示更多、760 DIP 宽度与浅/深主题切换 |

### 2.3 真实宿主从本地文件夹安装冒烟

使用已构建的 `XTools.exe --plugin-smoke` 指向 `_smoke/bookmarks`，设置临时 `XTOOLS_DATA_DIR`（不触碰真实用户数据），实际执行两次（输入 `bmgr` 与 `收藏网址 https://example.org/a`）：

- 两次退出码均为 0。
- 报告实际结果：

```text
安装：扩展已安装。
...
布局：挂载并更新成功
退出回填：文本=“”，输入块=0（无）
卸载：卸载成功，程序集已回收
```

- 宿主日志实际包含：

```text
[bookmarks] 书签库加载完成：数据文件不存在，使用空书签库。
[bookmarks] 书签插件已初始化：来源数=0，条目数=0。
[bookmarks] 插件加载成功，耗时 43 毫秒，命令数 2。
[bookmarks] 网址管理面板已释放。
插件卸载已请求，耗时 5 毫秒。
```

### 2.4 视觉与缩放渲染

探针 `--screenshot` 实际渲染并人工查看了以下截图（保存在 `tools/BookmarksProbe/screenshots/`）：

| 文件 | 场景 | 结果 |
| --- | --- | --- |
| `main-dark.png` | 960×500 DIP，深色，全部视图 | 左列来源/计数、右列行与操作、快照时间清晰 |
| `main-light.png` | 960×500 DIP，浅色 | 浅色令牌与对比度正常 |
| `main-dark-760.png` | 760×500 DIP，深色 | 左列 208 + 右列自适应，按钮可用，长文本省略不破版 |
| `main-light-125.png` | 960×500 DIP，1.25 倍渲染（1200×625 像素） | 125% 缩放渲染无溢出/截断 |
| `add-dark.png` | 960×500 DIP，`收藏网址` 预填新建表单 | 表单就地展开、标题框自动聚焦、URL 已预填 |
| `preview-dark.png` | 960×500 DIP，导入确认 | 显示有效/跳过数与将替换来源及确认/取消按钮 |
| `prompt-dark.png` | 960×500 DIP，读取失败 | 显示「旧数据未更改」错误提示与重试按钮 |

## 3. 决策文档第 05 节验收用例对照

| 场景 | 结果 | 验证位置 |
| --- | --- | --- |
| 新建 `gh` 指向 `https://github.com/`，输入 `go GH` 唯一结果并回车打开；再建 `Gh` 提示冲突 | 通过 | `StoreTests.RunSection05FindAndAlias`、`UiTests.TestAddEditDeletePinCopyOpenAsync` |
| `go g`、`google`、`bmgr`、无关文本不返回 `gh`，不自动联网 | 通过 | `ManifestTests`、`StoreTests.RunSection05FindAndAlias`；插件不包含任何网络/shell 代码 |
| 两份模拟 Bookmarks，嵌套中文目录含同一 URL；可按目录搜、合并显示一次、单独移除一个来源后另一份还在 | 通过 | `PolicyAndReaderTests.RunReader`、`StoreTests.RunImportMergeAndRemoval`、`UiTests.TestSeededSourcesFilterAndThemeAsync`、`UiTests.TestImportRefreshRemoveAndEmptyConfirmAsync` |
| 相同域名下 `/A`、`/a`、不同查询和片段不被错误合并 | 通过 | `PolicyAndReaderTests.RunPolicy`、`StoreTests.RunUrlMergingBoundaries` |
| `file`、`javascript`、`data`、用户信息被导入跳过，自建和激活拒绝 | 通过 | `PolicyAndReaderTests.RunReader`、`StoreTests.RunConcurrencyAndFailures`、`UiTests.TestCorruptStoreUiAsync` |
| 导入中取消、源文件截断、无权限时旧数据和自建项不变，有重试提示 | 通过 | `PolicyAndReaderTests.RunReader`（截断、文件占用读取失败、取消令牌）、`StoreTests.RunImportMergeAndRemoval`、`UiTests.TestImportRefreshRemoveAndEmptyConfirmAsync`（截断、取消预览、重试提示）、`UiTests.TestPrivacyStaleCallbackAndDisposeAsync`（待处理读取释放） |
| 搜索后删除或改址，再激活旧结果不打开错误地址 | 通过 | `StoreTests.RunStaleActivation`、`UiTests.TestAddEditDeletePinCopyOpenAsync` |
| 重启、连续刷新、万条书签连续搜索；自建及快照恢复，旧查询不覆盖新结果，无重复行 | 通过 | `StoreTests.RunRefreshPersistenceAndCorruption`、`StoreTests.RunTenThousandSearch`、`StoreTests.RunConcurrencyAndFailures` |
| 包白名单与可安装性 | 通过 | `LifecycleTests`（Release 输出）、`_smoke/bookmarks` 白名单暂存、真实宿主 `--plugin-smoke` 两次 |

## 4. 可安装插件包

路径：`_smoke/bookmarks/`

仅包含白名单文件（确认无 `XTools.Contracts`、Avalonia、FluentAvalonia、SkiaSharp、HarfBuzzSharp、PDB、runtimeconfig、探针或 runtimes）：

| 文件 | 大小 | SHA-256 |
| --- | --- | --- |
| `Bookmarks.dll` | 160768 B | `767140BB9D55DC8A3D5921F61486FCB70AE1E76DDFC1BD93A96273D8327EC4B3` |
| `plugin.json` | 2314 B | `0E38F67785463C5D5DF541E9FEBB43263CFC9F9D19191F6EBDD0DD529C95548E` |
| `Bookmarks.deps.json` | 463 B | `3B4A29C300D1E66F3980646E5C8BA8FF341C4A58EFE75BFDC6C1BD71FD9719A6` |
| `icon.png` | 8727 B | `A7EA3B3DEAF904B01B49325549139ED3CD484F82F9D99D3975E7E8C3E3393656` |
| `README.md` | 9313 B | `C8B2F551A1A6A6479C172E3AB431B039B04BCD2A4AB4D6AC4F2AB445CACAACE0` |

## 5. 未验证项及原因

- **真实浏览器用户档案导入**：按决策禁止以真实 Chrome/Edge 档案作为自动测试数据；全部使用临时目录中自行生成的 Chromium JSON 验证。真实路径识别规则（`Google\Chrome\User Data\<配置>\Bookmarks`、`Microsoft\Edge\User Data\<配置>\Bookmarks`）已由模拟同结构路径覆盖。
- **原生文件选择对话框的自动化点击**：探针使用 `FilePickerOverride` 替身验证导入/取消/重试全流程；真实宿主 smoke 验证了布局挂载，但未在自动化中点击系统原生文件选择窗口。
- **实际通过默认浏览器打开网页**：探针验证了 `ActivateAsync` 与管理面板返回 `CommandAction.OpenUrl` 且不拼接 shell；未实际拉起浏览器访问外网（避免外部副作用/联网验收）。
- **真实宿主中完整键盘逐键与无障碍审计**：管理面板全部使用标准可聚焦 Avalonia `Button`/`TextBox`/`CheckBox`，表单打开后通过 `Dispatcher.Post` 聚焦标题框；自动化验证了控件存在与表单打开，但未在真实宿主中进行人工 Tab/Enter 全流程或屏幕阅读器测试。
- **真实宿主中 `find` 命令的 UI 输入交互**：真实宿主 `--plugin-smoke` 的固定查询词不包含 `bm`/`go`，且其内建冒烟只驱动 `ui` 命令；`find` 的查询/激活已在探针处理器测试与测试宿主中验证，未在真实宿主窗口人工键入验证。
- **真实操作系统 125% DPI 显示器**：已以 1.25 倍比例离屏渲染并检查无溢出；未在 125% DPI 的真实显示器上由宿主窗口挂载手测。
- **其他浏览器格式 / 浏览器同步 / 后台文件监听**：按决策范围明确不做，未实现也不在本次验收范围。
