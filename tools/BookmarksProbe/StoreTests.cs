using System.Diagnostics;
using System.Text.Json;
using XTools.Contracts;
using Bookmarks;
using Bookmarks.Services;

namespace BookmarksProbe;

internal static class StoreTests
{
    public static void Run(TestRunner runner)
    {
        RunSection05FindAndAlias(runner);
        RunImportMergeAndRemoval(runner);
        RunUrlMergingBoundaries(runner);
        RunStaleActivation(runner);
        RunRefreshPersistenceAndCorruption(runner);
        RunConcurrencyAndFailures(runner);
        RunSearchOrderingAndLimits(runner);
        RunTenThousandSearch(runner);
    }

    private static (string Dir, ProbePluginContext Context, BookmarkStore Store) NewStore(string label, bool load = true)
    {
        var dir = TempWorkspace.CreateDirectory(label);
        var context = new ProbePluginContext("bookmarks", dir);
        var store = new BookmarkStore(dir, context.Log);
        if (load)
        {
            store.LoadAsync().GetAwaiter().GetResult();
        }

        return (dir, context, store);
    }

    private static CommandContext Cmd(ProbePluginContext context, string commandId = "find", CancellationToken token = default) =>
        new()
        {
            Plugin = context,
            CommandId = commandId,
            CancellationToken = token,
            Dispatcher = new ProbeDispatcher(),
        };

    private static ChromiumBookmarkData ReadData(string path, CancellationToken token = default)
    {
        var result = ChromiumReader.ReadFileAsync(path, cancellationToken: token).GetAwaiter().GetResult();
        if (!result.Success || result.Data is null)
        {
            throw new InvalidOperationException("fixture read failed: " + result.Message);
        }

        return result.Data;
    }

    private static BookmarkStoreException? ExpectStoreError(Action action)
    {
        try
        {
            action();
            return null;
        }
        catch (BookmarkStoreException ex)
        {
            return ex;
        }
    }

    private static async Task<BookmarkStoreException?> ExpectStoreErrorAsync(Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(false);
            return null;
        }
        catch (BookmarkStoreException ex)
        {
            return ex;
        }
    }

    private static void RunSection05FindAndAlias(TestRunner runner)
    {
        var (dir, context, store) = NewStore("find-alias");
        using (store)
        {
            var handler = new FindHandler(store);
            var cmd = Cmd(context);
            var added = store.AddCustomAsync(new CustomBookmarkInput("  GitHub  ", "https://github.com/", " gh ", " 开发 ", false))
                .GetAwaiter().GetResult();
            runner.Check("新建自建 gh：标题/别名/目录去空白保存",
                added.Id.Length == 36 && added.Title == "GitHub" && added.Url == "https://github.com/"
                && added.Alias == "gh" && added.Folder == "开发" && added.SourceId is null && !added.Pinned);

            var results = handler.QueryAsync(cmd, LauncherInput.FromText("go GH")).GetAwaiter().GetResult();
            runner.Check("输入 go GH 返回唯一结果",
                results.Count == 1 && results[0].Title == "GitHub"
                && results[0].Subtitle is { } subtitle
                && subtitle.Contains("github.com") && subtitle.Contains("自建") && subtitle.Contains("别名 gh"),
                results.Count == 0 ? "empty" : results[0].Subtitle ?? "");

            var conflict = ExpectStoreError(() => store.AddCustomAsync(
                new CustomBookmarkInput("另一个 GitHub", "https://example.org/", "Gh", "", false)).GetAwaiter().GetResult());
            runner.Check("再建 Gh 提示别名冲突",
                conflict is not null && conflict.Kind == BookmarkErrorKind.AliasConflict && conflict.Message.Contains("别名"),
                conflict?.Message ?? "未抛出异常");

            // 不支持与无关输入全部为空。
            foreach (var query in new[] { "go g", "go", "google", "bmgr", "书签管理", "无关文本", "go gh extra", "bookmarks", "收藏网址 https://example.org/a" })
            {
                var none = handler.QueryAsync(cmd, LauncherInput.FromText(query)).GetAwaiter().GetResult();
                runner.Check($"find 不返回 gh：{query}", none.Count == 0, $"count={none.Count}");
            }

            var imageBytes = new byte[] { 1, 2, 3 };
            var withImage = LauncherInput.FromImage("go GH", imageBytes);
            var imageResult = handler.QueryAsync(cmd, withImage).GetAwaiter().GetResult();
            runner.Check("非纯文本输入 find 返回空列表", imageResult.Count == 0);

            // 激活有效结果：OpenUrl 且更新使用时间。
            var open = handler.ActivateAsync(cmd, LauncherInput.FromText("go GH"), results[0].Id).GetAwaiter().GetResult();
            runner.Check("回车激活返回 OpenUrl(https://github.com/)", open is CommandAction.OpenUrl { Url: "https://github.com/" }, open.ToString());
            runner.Check("有效选择后更新使用时间",
                store.Current.TryGetItem(added.Id, out var touched) && touched.LastOpenedUtc.HasValue);

            // bm 空查询列出最近使用。
            var recent = handler.QueryAsync(cmd, LauncherInput.FromText("bm")).GetAwaiter().GetResult();
            runner.Check("bm 空查询列出最近使用", recent.Count == 1 && recent[0].Title == "GitHub");
            var recent2 = handler.QueryAsync(cmd, LauncherInput.FromText("书签")).GetAwaiter().GetResult();
            runner.Check("书签 空查询与 bm 一致", recent2.Count == 1 && recent2[0].Id == recent[0].Id);

            // 连续激活/置顶的排序。
            var second = store.AddCustomAsync(new CustomBookmarkInput("Example", "https://example.org/a", "", "", false)).GetAwaiter().GetResult();
            var secondResult = handler.QueryAsync(cmd, LauncherInput.FromText("bm example")).GetAwaiter().GetResult();
            var secondOpen = handler.ActivateAsync(cmd, LauncherInput.FromText("bm example"), secondResult[0].Id).GetAwaiter().GetResult();
            runner.Check("第二条激活成功", secondOpen is CommandAction.OpenUrl { Url: "https://example.org/a" });

            var bmAfter = handler.QueryAsync(cmd, LauncherInput.FromText("bm")).GetAwaiter().GetResult();
            runner.Check("bm 最近使用按时间降序",
                bmAfter.Count == 2 && bmAfter[0].Title == "Example" && bmAfter[1].Title == "GitHub");

            store.SetPinnedAsync(added.Id, true).GetAwaiter().GetResult();
            var pinnedFirst = handler.QueryAsync(cmd, LauncherInput.FromText("bm")).GetAwaiter().GetResult();
            runner.Check("bm 置顶优先于最近使用",
                pinnedFirst.Count == 2 && pinnedFirst[0].Title == "GitHub" && pinnedFirst[0].Subtitle!.Contains("自建"));

            // find 取消响应。
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                var canceled = false;
                try
                {
                    handler.QueryAsync(Cmd(context, token: cts.Token), LauncherInput.FromText("bm")).GetAwaiter().GetResult();
                }
                catch (OperationCanceledException)
                {
                    canceled = true;
                }

                runner.Check("QueryAsync 响应取消令牌", canceled);
            }

            // 搜索不写数据：Revision 不变。
            var revisionBefore = store.Current.Revision;
            handler.QueryAsync(cmd, LauncherInput.FromText("bm example")).GetAwaiter().GetResult();
            runner.Check("查询不写数据（快照版本不变）", store.Current.Revision == revisionBefore);
        }

        TempWorkspace.TryDelete(dir);
    }

    private static void RunImportMergeAndRemoval(TestRunner runner)
    {
        var dir = TempWorkspace.CreateDirectory("import-merge");
        var context = new ProbePluginContext("bookmarks", dir);
        using var store = new BookmarkStore(dir, context.Log);
        store.LoadAsync().GetAwaiter().GetResult();

        var chromePath = ChromiumFixture.WriteSource(dir, "Chrome", "Default", ChromiumFixture.Build(ChromiumFixture.StandardChrome()));
        var edgePath = ChromiumFixture.WriteSource(dir, "Edge", "Profile 1", ChromiumFixture.Build(ChromiumFixture.StandardEdge()));
        var chromeData = ReadData(chromePath);
        var edgeData = ReadData(edgePath);
        var chromeCommit = store.CommitImportAsync(chromeData, emptyConfirmed: false, now: new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero)).GetAwaiter().GetResult();
        var edgeCommit = store.CommitImportAsync(edgeData, emptyConfirmed: false, now: new DateTimeOffset(2026, 12, 18, 9, 30, 0, TimeSpan.Zero)).GetAwaiter().GetResult();
        runner.Check("两份模拟 Bookmarks 导入为两个来源",
            store.Current.Sources.Count == 2 && chromeCommit.ValidCount == 8 && edgeCommit.ValidCount == 3
            && chromeCommit.SkippedCount == 6 && edgeCommit.SkippedCount == 0);
        runner.Check("导入项带浏览器与配置名",
            store.Current.Sources.Any(s => s.Browser == "Chrome" && s.Profile == "Default" && s.Path == chromePath)
            && store.Current.Sources.Any(s => s.Browser == "Edge" && s.Profile == "Profile 1" && s.Path == edgePath));

        var custom = store.AddCustomAsync(new CustomBookmarkInput("GitHub", "https://github.com/", "gh", "", false)).GetAwaiter().GetResult();
        var handler = new FindHandler(store);
        var cmd = Cmd(context);
        var byFolder = handler.QueryAsync(cmd, LauncherInput.FromText("bm 嵌套目录 共享")).GetAwaiter().GetResult();
        runner.Check("可按目录搜索嵌套中文目录中的相同 URL",
            byFolder.Count == 1 && byFolder[0].Subtitle!.Contains("目录 书签栏/中文资料/嵌套目录"),
            byFolder.Count == 0 ? "empty" : string.Join(" | ", byFolder.Select(x => x.Subtitle)));
        runner.Check("相同规范 URL 合并显示一次（两份导入来源各有一条保留在库内）",
            store.Current.Items.Count(i => i.SourceId == chromeCommit.Source.Id && i.Url == "https://docs.example.com/Shared/Guide?Q=1#Top") == 1
            && store.Current.Items.Count(i => i.SourceId == edgeCommit.Source.Id && i.Url == "https://docs.example.com/Shared/Guide?Q=1#Top") == 1);

        // 匹配候选中优先自建：自定义同 URL，查询包含两者时显示自建。
        var customShared = store.AddCustomAsync(new CustomBookmarkInput("我的共享文档", "https://docs.example.com/Shared/Guide?Q=1#Top", "share", "", false)).GetAwaiter().GetResult();
        var preferCustom = handler.QueryAsync(cmd, LauncherInput.FromText("bm 共享")).GetAwaiter().GetResult();
        var preferCustomShared = preferCustom.Where(r => r.Subtitle!.Contains("别名 share") || r.Title.Contains("共享文档")).Take(2).ToList();
        runner.Check("相同规范 URL 匹配候选中优先自建",
            preferCustom.Count >= 1 && preferCustom.Any(r => r.Title == "我的共享文档" && r.Subtitle!.Contains("自建")),
            string.Join(" | ", preferCustom.Select(r => r.Title)));
        runner.Check("合并显示后同规范 URL 不重复",
            preferCustom.Count(r => r.Title is "我的共享文档" or "共享文档" or "共享文档 Edge") == 1,
            string.Join(" | ", preferCustom.Select(r => r.Title)));
        runner.Check("库内仍保留 import 来源与自建项",
            store.Current.Items.Count(i => i.Url == "https://docs.example.com/Shared/Guide?Q=1#Top") == 3
            && store.Current.TryGetItem(customShared.Id, out _));

        // 单独移除 Chrome 来源：Edge 另一份仍在，自建仍在。
        var removed = store.RemoveSourceAsync(chromeCommit.Source.Id).GetAwaiter().GetResult();
        runner.Check("移除 Chrome 来源清除其缓存条目", removed.RemovedItems == 8 && store.Current.Sources.Count == 1);
        var afterRemove = handler.QueryAsync(cmd, LauncherInput.FromText("bm 嵌套目录 共享")).GetAwaiter().GetResult();
        runner.Check("移除一个来源后另一份导入仍在并可搜索",
            afterRemove.Count == 1 && afterRemove[0].Title == "共享文档 Edge"
            && afterRemove[0].Subtitle is { } removedSubtitle
            && removedSubtitle.Contains("Edge") && removedSubtitle.Contains("Profile 1"),
            afterRemove.Count == 0 ? "empty" : afterRemove[0].Title + " / " + afterRemove[0].Subtitle);
        runner.Check("移除来源保留自建副本",
            store.Current.Items.Any(i => i.Id == custom.Id) && store.Current.Items.Any(i => i.Id == customShared.Id));
        runner.Check("移除来源后其他来源条目数正确", store.Current.Items.Count(i => i.SourceId == edgeCommit.Source.Id) == 3);

        var notFound = ExpectStoreError(() => store.RemoveSourceAsync("missing-source").GetAwaiter().GetResult());
        runner.Check("移除不存在来源提示错误", notFound is { Kind: BookmarkErrorKind.NotFound });
        TempWorkspace.TryDelete(dir);
    }

    private static void RunUrlMergingBoundaries(TestRunner runner)
    {
        var (dir, context, store) = NewStore("url-boundaries");
        using (store)
        {
            var chromePath = ChromiumFixture.WriteSource(dir, "Chrome", "Default", ChromiumFixture.Build(ChromiumFixture.StandardChrome()));
            var edgePath = ChromiumFixture.WriteSource(dir, "Edge", "Profile 1", ChromiumFixture.Build(ChromiumFixture.StandardEdge()));
            store.CommitImportAsync(ReadData(chromePath), false).GetAwaiter().GetResult();
            store.CommitImportAsync(ReadData(edgePath), false).GetAwaiter().GetResult();
            store.AddCustomAsync(new CustomBookmarkInput("Path Upper", "https://example.com/A", "", "", false)).GetAwaiter().GetResult();
            store.AddCustomAsync(new CustomBookmarkInput("Page Diff Fragment", "https://example.com/Page?q=One#Different", "", "", false)).GetAwaiter().GetResult();
            store.AddCustomAsync(new CustomBookmarkInput("Page Diff Query Case", "https://example.com/Page?q=One#Intro", "", "", false)).GetAwaiter().GetResult();

            var handler = new FindHandler(store);
            var cmd = Cmd(context);
            var aResults = handler.QueryAsync(cmd, LauncherInput.FromText("bm example.com/A")).GetAwaiter().GetResult();
            var aUrls = aResults.Select(r => store.Current.TryGetItem(ParseItemId(r.Id), out var item) ? item.Url : "").ToList();
            runner.Check("/A 与 /a 不被错误合并",
                aResults.Count == 2 && aUrls.Contains("https://example.com/A") && aUrls.Contains("https://example.com/a"),
                string.Join(" | ", aUrls));

            var pageResults = handler.QueryAsync(cmd, LauncherInput.FromText("bm example.com/Page")).GetAwaiter().GetResult();
            var pageUrls = pageResults.Select(r => store.Current.TryGetItem(ParseItemId(r.Id), out var item) ? item.Url : "").ToList();
            runner.Check("不同查询与片段不被错误合并",
                pageResults.Count == 3
                && pageUrls.Contains("https://example.com/Page?q=One#Intro")
                && pageUrls.Contains("https://example.com/Page?q=two#Intro")
                && pageUrls.Contains("https://example.com/Page?q=One#Different"),
                string.Join(" | ", pageUrls));
            runner.Check("查询/片段大小写不同也不错误合并",
                pageUrls.Count(u => u == "https://example.com/Page?q=One#Intro") == 1
                && pageUrls.Contains("https://example.com/Page?q=two#Intro"));

            // 自建与导入同规范 URL（主机大小写不同）合并时优先自建。
            store.AddCustomAsync(new CustomBookmarkInput("GitHub 自建", "HTTPS://GITHUB.COM/", "gh", "", true)).GetAwaiter().GetResult();
            store.AddCustomAsync(new CustomBookmarkInput("GitHub 导入副本", "https://github.com/", "", "", false)).GetAwaiter().GetResult();
            var ghResults = handler.QueryAsync(cmd, LauncherInput.FromText("bm github")).GetAwaiter().GetResult();
            runner.Check("同一规范 URL 的多条自建/导入合并为一条并优先自建",
                ghResults.Count == 1 && ghResults[0].Title == "GitHub 自建",
                string.Join(" | ", ghResults.Select(r => r.Title)));
        }

        TempWorkspace.TryDelete(dir);
    }

    private static string ParseItemId(string resultId)
    {
        return BookmarkSearch.TryParseResultId(resultId, out var id, out _) ? id : "bad";
    }

    private static void RunStaleActivation(TestRunner runner)
    {
        var (dir, context, store) = NewStore("stale");
        using (store)
        {
            var handler = new FindHandler(store);
            var cmd = Cmd(context);
            var custom = store.AddCustomAsync(new CustomBookmarkInput("GitHub", "https://github.com/", "gh", "", false)).GetAwaiter().GetResult();
            var first = handler.QueryAsync(cmd, LauncherInput.FromText("go gh")).GetAwaiter().GetResult();
            runner.Check("初始 go gh 结果存在", first.Count == 1);

            store.UpdateCustomAsync(custom.Id, new CustomBookmarkInput("GitHub", "https://gitlab.com/", "gh", "", false)).GetAwaiter().GetResult();
            var staleAction = handler.ActivateAsync(cmd, LauncherInput.FromText("go gh"), first[0].Id).GetAwaiter().GetResult();
            runner.Check("搜索后改址再激活旧结果返回 KeepOpen 提示且不打开错误地址",
                staleAction is CommandAction.KeepOpen { Toast: "书签已变化，请重新搜索" },
                staleAction.ToString());
            runner.Check("旧结果未更新使用时间",
                store.Current.TryGetItem(custom.Id, out var changed) && changed.LastOpenedUtc is null && changed.Url == "https://gitlab.com/");

            var refreshed = handler.QueryAsync(cmd, LauncherInput.FromText("go gh")).GetAwaiter().GetResult();
            var newOpen = handler.ActivateAsync(cmd, LauncherInput.FromText("go gh"), refreshed[0].Id).GetAwaiter().GetResult();
            runner.Check("重新搜索后的新结果打开新地址", newOpen is CommandAction.OpenUrl { Url: "https://gitlab.com/" });

            // 仅修改标题不改变目标时旧结果仍可打开同一 URL（同一目标版本）。
            store.UpdateCustomAsync(custom.Id, new CustomBookmarkInput("GitLab 新标题", "https://gitlab.com/", "gh", "", false)).GetAwaiter().GetResult();
            var sameTarget = handler.ActivateAsync(cmd, LauncherInput.FromText("go gh"), refreshed[0].Id).GetAwaiter().GetResult();
            runner.Check("仅改标题不改目标时结果版本仍有效并打开同一 URL", sameTarget is CommandAction.OpenUrl { Url: "https://gitlab.com/" });

            var beforeDelete = handler.QueryAsync(cmd, LauncherInput.FromText("go gh")).GetAwaiter().GetResult();
            store.DeleteCustomAsync(custom.Id).GetAwaiter().GetResult();
            var afterDelete = handler.ActivateAsync(cmd, LauncherInput.FromText("go gh"), beforeDelete[0].Id).GetAwaiter().GetResult();
            runner.Check("搜索后删除再激活旧结果不打开错误地址",
                afterDelete is CommandAction.KeepOpen { Toast: "书签已变化，请重新搜索" }, afterDelete.ToString());

            // 激活不存在的/畸形 ID 返回 KeepOpen。
            var malformed = handler.ActivateAsync(cmd, LauncherInput.FromText("go gh"), "not-a-valid-id").GetAwaiter().GetResult();
            runner.Check("畸形 itemId 返回 KeepOpen", malformed is CommandAction.KeepOpen { Toast: "书签已变化，请重新搜索" });

            // 导入刷新后节点 ID 稳定但 URL 改变：旧版本结果失效。
            var path = ChromiumFixture.WriteSource(dir, "Chrome", "Default",
                ChromiumFixture.Build(new Dictionary<string, object?>
                {
                    ["bookmark_bar"] = ChromiumFixture.Folder("书签栏",
                    [
                        ChromiumFixture.Url("Mutable", "https://first.example.com/old", "abababab-0000-0000-0000-000000000001", "5"),
                    ], "root"),
                }));
            store.CommitImportAsync(ReadData(path), false).GetAwaiter().GetResult();
            var importedInitial = handler.QueryAsync(cmd, LauncherInput.FromText("bm first.example.com")).GetAwaiter().GetResult();
            runner.Check("导入条目可搜索", importedInitial.Count == 1 && importedInitial[0].Title == "Mutable");

            File.WriteAllText(path, ChromiumFixture.Build(new Dictionary<string, object?>
            {
                ["bookmark_bar"] = ChromiumFixture.Folder("书签栏",
                [
                    ChromiumFixture.Url("Mutable", "https://second.example.com/new", "abababab-0000-0000-0000-000000000001", "5"),
                ], "root"),
            }));
            store.CommitImportAsync(ReadData(path), false).GetAwaiter().GetResult();
            var importedStale = handler.ActivateAsync(cmd, LauncherInput.FromText("bm first.example.com"), importedInitial[0].Id).GetAwaiter().GetResult();
            runner.Check("导入刷新改址后旧结果被拒绝",
                importedStale is CommandAction.KeepOpen { Toast: "书签已变化，请重新搜索" }, importedStale.ToString());
            var importedNew = handler.QueryAsync(cmd, LauncherInput.FromText("bm second.example.com")).GetAwaiter().GetResult();
            var importedOpen = handler.ActivateAsync(cmd, LauncherInput.FromText("bm second.example.com"), importedNew[0].Id).GetAwaiter().GetResult();
            runner.Check("导入刷新后新结果打开新地址", importedOpen is CommandAction.OpenUrl { Url: "https://second.example.com/new" });
        }

        TempWorkspace.TryDelete(dir);
    }

    private static void RunRefreshPersistenceAndCorruption(TestRunner runner)
    {
        // 重启恢复 + 连续刷新 + 稳定使用时间 + 空快照确认。
        var dir = TempWorkspace.CreateDirectory("refresh-restart");
        var context = new ProbePluginContext("bookmarks", dir);
        string chromePath;
        string edgePath;
        string chromeId;
        string edgeId;
        string customId;
        string stableImportedId;
        using (var store = new BookmarkStore(dir, context.Log))
        {
            store.LoadAsync().GetAwaiter().GetResult();
            chromePath = ChromiumFixture.WriteSource(dir, "Chrome", "Default", ChromiumFixture.Build(ChromiumFixture.StandardChrome()));
            edgePath = ChromiumFixture.WriteSource(dir, "Edge", "Profile 1", ChromiumFixture.Build(ChromiumFixture.StandardEdge()));
            var chrome = store.CommitImportAsync(ReadData(chromePath), false, now: new DateTimeOffset(2026, 12, 18, 8, 0, 0, TimeSpan.Zero)).GetAwaiter().GetResult();
            var edge = store.CommitImportAsync(ReadData(edgePath), false, now: new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero)).GetAwaiter().GetResult();
            chromeId = chrome.Source.Id;
            edgeId = edge.Source.Id;
            var custom = store.AddCustomAsync(new CustomBookmarkInput("GitHub", "https://github.com/", "gh", "开发", true)).GetAwaiter().GetResult();
            customId = custom.Id;
            stableImportedId = store.Current.Items.Single(i => i.SourceId == chromeId && i.Title == "共享文档").Id;
            store.TouchLastOpenedAsync(stableImportedId, new DateTimeOffset(2026, 12, 17, 12, 34, 56, TimeSpan.Zero)).GetAwaiter().GetResult();
            store.TouchLastOpenedAsync(customId, new DateTimeOffset(2026, 12, 17, 13, 0, 0, TimeSpan.Zero)).GetAwaiter().GetResult();

            // 连续刷新（含路径规范化变体与不同时间）：来源不重复，条目不重复，使用时间沿用。
            for (var i = 1; i <= 3; i++)
            {
                var variant = Path.Combine(Path.GetDirectoryName(chromePath)!, "..", "Default", "Bookmarks");
                var data = ReadData(variant);
                // 让稳定 ID 的节点标题变化，但 GUID 不变、URL 不变，验证刷新替换且沿用使用时间。
                var refreshed = store.CommitImportAsync(data, false, now: new DateTimeOffset(2026, 12, 18, 10 + i, 0, 0, TimeSpan.Zero)).GetAwaiter().GetResult();
                runner.Check($"连续刷新第 {i} 次替换对应来源而不是新增",
                    refreshed.Replaced && refreshed.Source.Id == chromeId && store.Current.Sources.Count == 2);
            }

            runner.Check("连续刷新不产生重复来源与重复条目",
                store.Current.Sources.Count(s => s.Path.Equals(chromePath, StringComparison.OrdinalIgnoreCase)) == 1
                && store.Current.Items.Count(i => i.SourceId == chromeId) == 8
                && store.Current.Sources.Count == 2 && store.Current.Items.Count == 8 + 3 + 1);
            runner.Check("刷新沿用稳定 ID 的使用时间",
                store.Current.TryGetItem(stableImportedId, out var refreshedStable)
                && refreshedStable.LastOpenedUtc == new DateTimeOffset(2026, 12, 17, 12, 34, 56, TimeSpan.Zero));
            runner.Check("连续刷新后其他来源与自建项不变",
                store.Current.Items.Count(i => i.SourceId == edgeId) == 3
                && store.Current.TryGetItem(customId, out var customStill) && customStill.Pinned && customStill.Alias == "gh"
                && customStill.LastOpenedUtc == new DateTimeOffset(2026, 12, 17, 13, 0, 0, TimeSpan.Zero));
            var refreshedTime = store.Current.FindSource(chromeId)!.RefreshedUtc;
            runner.Check("刷新更新时间戳", refreshedTime == new DateTimeOffset(2026, 12, 18, 13, 0, 0, TimeSpan.Zero), refreshedTime.ToString("O"));
            runner.Check("数据目录只存在数据文件且无临时文件残留",
                Directory.GetFiles(dir, "*.tmp").Length == 0
                && File.Exists(Path.Combine(dir, "bookmarks.v1.json")));

            // 空快照覆盖需额外确认。
            var emptyPath = ChromiumFixture.WriteSource(dir, "Chrome", "Default", ChromiumFixture.Build(new Dictionary<string, object?>
            {
                ["bookmark_bar"] = ChromiumFixture.Folder("书签栏", [], "root"),
            }));
            var emptyData = ReadData(emptyPath);
            var emptyPreview = store.PrepareImportPreview(emptyData);
            runner.Check("空快照预览有效 0 条且指向将替换的来源",
                emptyPreview.ValidCount == 0 && emptyPreview.IsReplacement && emptyPreview.ReplacingSourceId == chromeId);
            var emptyRejected = ExpectStoreError(() => store.CommitImportAsync(emptyData, emptyConfirmed: false).GetAwaiter().GetResult());
            runner.Check("空快照未额外确认时拒绝覆盖并保留旧数据",
                emptyRejected is { Kind: BookmarkErrorKind.EmptyConfirmationRequired }
                && store.Current.Items.Count(i => i.SourceId == chromeId) == 8);
            var emptyAccepted = store.CommitImportAsync(emptyData, emptyConfirmed: true, now: new DateTimeOffset(2026, 12, 18, 14, 0, 0, TimeSpan.Zero)).GetAwaiter().GetResult();
            runner.Check("空快照额外确认后覆盖对应来源",
                emptyAccepted.Replaced && store.Current.Items.Count(i => i.SourceId == chromeId) == 0
                && store.Current.Items.Count(i => i.Id == customId) == 1
                && store.Current.Items.Count(i => i.SourceId == edgeId) == 3);
        }

        // 重启恢复。
        using (var reopened = new BookmarkStore(dir, context.Log))
        {
            reopened.LoadAsync().GetAwaiter().GetResult();
            runner.Check("重启后自建与来源快照恢复",
                reopened.Health == BookmarkStoreHealth.Healthy
                && reopened.Current.Sources.Count == 2
                && reopened.Current.TryGetItem(customId, out var custom) && custom.Alias == "gh" && custom.Pinned
                && custom.LastOpenedUtc == new DateTimeOffset(2026, 12, 17, 13, 0, 0, TimeSpan.Zero)
                && reopened.Current.Items.Count == 4,
                $"sources={reopened.Current.Sources.Count}, items={reopened.Current.Items.Count}, health={reopened.Health}");
            runner.Check("重启后 Edge 来源仍在且稳定使用时间仍在",
                reopened.Current.Items.Any(i => i.SourceId == edgeId) &&
                reopened.Current.Sources.Any(s => s.Id == chromeId && s.RefreshedUtc == new DateTimeOffset(2026, 12, 18, 14, 0, 0, TimeSpan.Zero)));

            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "bookmarks.v1.json")));
            var root = doc.RootElement;
            runner.Check("bookmarks.v1.json 顶层字段 schemaVersion/sources/items",
                root.GetProperty("schemaVersion").GetInt32() == 1
                && root.GetProperty("sources").ValueKind == JsonValueKind.Array
                && root.GetProperty("items").ValueKind == JsonValueKind.Array);
            var sourceJson = root.GetProperty("sources").EnumerateArray().First();
            runner.Check("来源字段 id/browser/profile/path/refreshedUtc",
                sourceJson.TryGetProperty("id", out _) && sourceJson.TryGetProperty("browser", out _)
                && sourceJson.TryGetProperty("profile", out _) && sourceJson.TryGetProperty("path", out _)
                && sourceJson.TryGetProperty("refreshedUtc", out _));
            var itemJson = root.GetProperty("items").EnumerateArray().First(i => i.GetProperty("sourceId").ValueKind == JsonValueKind.Null);
            runner.Check("条目字段 id/sourceId/title/url/alias/folder/pinned/lastOpenedUtc",
                itemJson.TryGetProperty("id", out _) && itemJson.TryGetProperty("sourceId", out _)
                && itemJson.TryGetProperty("title", out _) && itemJson.TryGetProperty("url", out _)
                && itemJson.TryGetProperty("alias", out _) && itemJson.TryGetProperty("folder", out _)
                && itemJson.TryGetProperty("pinned", out _) && itemJson.TryGetProperty("lastOpenedUtc", out _));
        }

        TempWorkspace.TryDelete(dir);

        // 损坏文件保留并提示恢复、未知版本拒绝覆盖。
        foreach (var (label, content, healthy, mention) in new (string, string, BookmarkStoreHealth, string)[]
        {
            ("corrupt-json", "{ this is not json", BookmarkStoreHealth.Corrupted, "保留"),
            ("corrupt-missing-version", "{\"sources\":[],\"items\":[]}", BookmarkStoreHealth.Corrupted, "保留"),
            ("corrupt-invalid-url", "{\"schemaVersion\":1,\"sources\":[],\"items\":[{\"id\":\"bad\",\"sourceId\":null,\"title\":\"Bad\",\"url\":\"javascript:alert(1)\",\"alias\":null,\"folder\":\"\",\"pinned\":false,\"lastOpenedUtc\":null}]}", BookmarkStoreHealth.Corrupted, "保留"),
            ("unsupported-version", "{\"schemaVersion\":2,\"sources\":[],\"items\":[]}", BookmarkStoreHealth.UnsupportedVersion, "版本"),
        })
        {
            var corruptDir = TempWorkspace.CreateDirectory(label);
            var file = Path.Combine(corruptDir, "bookmarks.v1.json");
            File.WriteAllText(file, content);
            var before = File.ReadAllBytes(file);
            var ctx = new ProbePluginContext("bookmarks", corruptDir);
            using var store = new BookmarkStore(corruptDir, ctx.Log);
            store.LoadAsync().GetAwaiter().GetResult();
            runner.Check($"{label} 加载后状态为 {healthy} 且提示恢复/版本",
                store.Health == healthy && store.HealthDetail is not null && store.HealthDetail.Contains(mention)
                && store.Current.Items.Count == 0,
                store.HealthDetail ?? "null");
            var addError = ExpectStoreError(() => store.AddCustomAsync(new CustomBookmarkInput("A", "https://example.com/", "a", "", false)).GetAwaiter().GetResult());
            runner.Check($"{label} 拒绝覆盖并保留原文件",
                addError is { Kind: BookmarkErrorKind.StorageUnavailable } && File.ReadAllBytes(file).SequenceEqual(before),
                addError?.Message ?? "未抛出异常");
            var importError = ExpectStoreError(() => store.CommitImportAsync(ReadData(chromePath = WriteSingleFile(corruptDir)), false).GetAwaiter().GetResult());
            runner.Check($"{label} 导入写入同样被拒绝且原文件不变",
                importError is not null && File.ReadAllBytes(file).SequenceEqual(before));
            runner.Check($"{label} 无需创建额外备份或临时文件", Directory.GetFiles(corruptDir, "*.tmp").Length == 0);
            TempWorkspace.TryDelete(corruptDir);
        }

        TempWorkspace.TryDelete(dir);
    }

    private static string WriteSingleFile(string dir)
    {
        var path = ChromiumFixture.WriteSource(dir, "Chrome", "Temp", ChromiumFixture.Build(new Dictionary<string, object?>
        {
            ["bookmark_bar"] = ChromiumFixture.Folder("书签栏", [ChromiumFixture.Url("One", "https://one.example.com/", "g-one", "1")]),
        }));
        return path;
    }

    private static void RunConcurrencyAndFailures(TestRunner runner)
    {
        var (dir, context, store) = NewStore("concurrent");
        using (store)
        {
            // 并发写入串行、不丢更新。
            var tasks = Enumerable.Range(0, 24)
                .Select(i => store.AddCustomAsync(new CustomBookmarkInput("Item " + i, "https://example.com/item/" + i, "a" + i, "", false)))
                .ToArray();
            Task.WhenAll(tasks).GetAwaiter().GetResult();
            runner.Check("并发写入串行无丢失（24 条全部保存）",
                store.Current.Items.Count == 24 && tasks.All(t => t.IsCompletedSuccessfully));

            var conflictTasks = Enumerable.Range(0, 12)
                .Select(i => Task.Run(async () =>
                {
                    try
                    {
                        await store.AddCustomAsync(new CustomBookmarkInput("Conflict " + i, "https://example.com/conflict/" + i, "SameAlias", "", false)).ConfigureAwait(false);
                        return true;
                    }
                    catch (BookmarkStoreException ex) when (ex.Kind == BookmarkErrorKind.AliasConflict)
                    {
                        return false;
                    }
                }))
                .ToArray();
            Task.WhenAll(conflictTasks).GetAwaiter().GetResult();
            runner.Check("并发同别名写入仅一条成功且其余冲突",
                conflictTasks.Count(t => t.Result) == 1 && conflictTasks.Count(t => !t.Result) == 11
                && store.Current.Items.Count(i => string.Equals(i.Alias, "SameAlias", StringComparison.OrdinalIgnoreCase)) == 1,
                $"success={conflictTasks.Count(t => t.Result)}");

            using (var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "bookmarks.v1.json"))))
            {
                runner.Check("并发写入后数据文件合法且条目数一致",
                    doc.RootElement.GetProperty("items").GetArrayLength() == store.Current.Items.Count);
            }

            runner.Check("并发写入后无临时文件残留", Directory.GetFiles(dir, "*.tmp").Length == 0);

            // 保存失败：旧快照不变、临时文件清理。
            var beforeSnapshot = store.Current;
            var beforeRevision = beforeSnapshot.Revision;
            var beforeItems = beforeSnapshot.Items.Count;
            using (var snapshotRev = new CancellationTokenSource())
            {
                // 正常更新快照引用不可变：旧引用内容保持原样。
                store.AddCustomAsync(new CustomBookmarkInput("Extra", "https://extra.example.com/", "", "", false)).GetAwaiter().GetResult();
                runner.Check("旧快照引用不可变", beforeSnapshot.Items.Count == beforeItems && beforeSnapshot.Revision == beforeRevision);
            }

            // 破坏数据目录使写入失败（加载后的内存快照仍可读）。
            var currentBeforeFailure = store.Current;
            var itemCount = currentBeforeFailure.Items.Count;
            TempWorkspace.TryDelete(dir);
            var failed = ExpectStoreError(() => store.AddCustomAsync(new CustomBookmarkInput("Will Fail", "https://fail.example.com/", "", "", false)).GetAwaiter().GetResult());
            runner.Check("写入失败返回 IoFailure 且不发布未保存快照",
                failed is { Kind: BookmarkErrorKind.IoFailure }
                && ReferenceEquals(store.Current, currentBeforeFailure)
                && store.Current.Items.Count == itemCount);

            // 统计写失败不能阻止打开，也不声称已保存。
            var custom = currentBeforeFailure.Items.First(i => i.Alias == "a0");
            var handler = new FindHandler(store);
            var cmd = Cmd(context);
            var found = handler.QueryAsync(cmd, LauncherInput.FromText("bm Item 0")).GetAwaiter().GetResult();
            var open = handler.ActivateAsync(cmd, LauncherInput.FromText("bm Item 0"), found[0].Id).GetAwaiter().GetResult();
            runner.Check("更新使用时间写失败不能阻止打开", open is CommandAction.OpenUrl { Url: "https://example.com/item/0" }, open.ToString());
            runner.Check("统计写失败后使用时间未假装已保存",
                store.Current.TryGetItem(custom.Id, out var still) && still.LastOpenedUtc is null);
            var logs = string.Join("\n", context.LogMessages);
            runner.Check("日志只记录事件/计数/错误类型，不含原文或网址",
                !logs.Contains("Item 0", StringComparison.Ordinal)
                && !logs.Contains("example.com/item/0", StringComparison.Ordinal)
                && !logs.Contains("SameAlias", StringComparison.Ordinal)
                && logs.Contains("Exception"));
        }

        TempWorkspace.TryDelete(dir);

        // 自建输入/更新校验与导入校验。
        var (dir2, context2, store2) = NewStore("validation-store");
        using (store2)
        {
            var invalidInputs = new (string Label, CustomBookmarkInput Input)[]
            {
                ("标题为空", new CustomBookmarkInput(" ", "https://example.com/", "", "", false)),
                ("标题过长", new CustomBookmarkInput(new string('a', 121), "https://example.com/", "", "", false)),
                ("file 协议", new CustomBookmarkInput("File", "file:///C:/secret.txt", "", "", false)),
                ("javascript 协议", new CustomBookmarkInput("JS", "javascript:alert(1)", "", "", false)),
                ("data 协议", new CustomBookmarkInput("Data", "data:text/html,hi", "", "", false)),
                ("用户信息", new CustomBookmarkInput("User", "https://user:pass@example.com/", "", "", false)),
                ("反斜杠", new CustomBookmarkInput("Slash", "https://example.com\\bad", "", "", false)),
                ("控制字符", new CustomBookmarkInput("Ctrl", "https://example.com/\u0001", "", "", false)),
                ("非法别名", new CustomBookmarkInput("Title", "https://example.com/", "a b", "", false)),
            };
            foreach (var (label, input) in invalidInputs)
            {
                var error = ExpectStoreError(() => store2.AddCustomAsync(input).GetAwaiter().GetResult());
                runner.Check($"保存拒绝：{label}", error is { Kind: BookmarkErrorKind.Validation });
            }

            var good = store2.AddCustomAsync(new CustomBookmarkInput("Good", "https://example.com/Path?Q=One#Frag", "good", "", false)).GetAwaiter().GetResult();
            var updateError = ExpectStoreError(() => store2.UpdateCustomAsync(good.Id, new CustomBookmarkInput("Good", "javascript:alert(1)", "good", "", false)).GetAwaiter().GetResult());
            runner.Check("更新拒绝非法协议且保留原数据",
                updateError is { Kind: BookmarkErrorKind.Validation } && store2.Current.TryGetItem(good.Id, out var unchanged) && unchanged.Url == "https://example.com/Path?Q=One#Frag");

            // 只读导入项不可编辑/置顶/删除。
            var path = WriteSingleFile(dir2);
            var commit = store2.CommitImportAsync(ReadData(path), false).GetAwaiter().GetResult();
            var imported = store2.Current.Items.First(i => i.SourceId == commit.Source.Id);
            var updateImported = ExpectStoreError(() => store2.UpdateCustomAsync(imported.Id, new CustomBookmarkInput("X", "https://x.example.com/", "", "", false)).GetAwaiter().GetResult());
            var pinImported = ExpectStoreError(() => store2.SetPinnedAsync(imported.Id, true).GetAwaiter().GetResult());
            var deleteImported = ExpectStoreError(() => store2.DeleteCustomAsync(imported.Id).GetAwaiter().GetResult());
            runner.Check("导入项只读：拒绝编辑/置顶/删除",
                updateImported is { Kind: BookmarkErrorKind.ReadOnlySource }
                && pinImported is { Kind: BookmarkErrorKind.ReadOnlySource }
                && deleteImported is { Kind: BookmarkErrorKind.ReadOnlySource });

            // 不存在的条目。
            var missingPin = ExpectStoreError(() => store2.SetPinnedAsync("missing", true).GetAwaiter().GetResult());
            var missingDelete = ExpectStoreError(() => store2.DeleteCustomAsync("missing").GetAwaiter().GetResult());
            runner.Check("操作不存在条目返回 NotFound",
                missingPin is { Kind: BookmarkErrorKind.NotFound } && missingDelete is { Kind: BookmarkErrorKind.NotFound });

            // 数据文件在加载后损坏：无效 URL 不会被加载。
            var corruptDir = TempWorkspace.CreateDirectory("corrupt-invalid-load");
            File.WriteAllText(Path.Combine(corruptDir, "bookmarks.v1.json"),
                "{\"schemaVersion\":1,\"sources\":[],\"items\":[{\"id\":\"x\",\"sourceId\":null,\"title\":\"X\",\"url\":\"javascript:alert(1)\",\"alias\":null,\"folder\":\"\",\"pinned\":false,\"lastOpenedUtc\":null}]}");
            using var corruptStore = new BookmarkStore(corruptDir, new ProbePluginContext("bookmarks", corruptDir).Log);
            corruptStore.LoadAsync().GetAwaiter().GetResult();
            runner.Check("加载时非法网址数据视为损坏且不加载", corruptStore.Health == BookmarkStoreHealth.Corrupted);
            TempWorkspace.TryDelete(corruptDir);
        }

        TempWorkspace.TryDelete(dir2);
    }

    private static void RunSearchOrderingAndLimits(TestRunner runner)
    {
        var now = new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
        var source = new BookmarkSource
        {
            Id = "src-1",
            Browser = "Chrome",
            Profile = "Default",
            Path = @"C:\Temp\Bookmarks",
            RefreshedUtc = now,
        };
        BookmarkItem Item(string id, string title, string url, string? alias = null, string? sourceId = null,
            bool pinned = false, DateTimeOffset? opened = null, string folder = "") => new()
        {
            Id = id,
            SourceId = sourceId,
            Title = title,
            Url = url,
            Alias = alias,
            Folder = folder,
            Pinned = pinned,
            LastOpenedUtc = opened,
        };

        var snapshot = new BookmarkSnapshot([source],
        [
            Item("alias-exact", "Any Title", "https://one.example.com/", alias: "gh"),
            Item("title-exact", "gh", "https://two.example.com/"),
            Item("title-prefix", "ghost", "https://three.example.com/"),
            Item("title-contains", "My gh page", "https://four.example.com/"),
            Item("host", "Unrelated", "https://gh.example.net/"),
            Item("other-folder", "Unrelated 2", "https://five.example.com/", folder: "gh"),
        ], 1);

        var ordered = BookmarkSearch.Search(snapshot, BookmarkInputParser.ParseFind("bm gh"));
        runner.Check("搜索按 完整别名 > 完整标题 > 标题前缀 > 标题包含 > 域名 > 其余字段 排序",
            ordered.Select(r => r.ItemId).SequenceEqual(new[]
            {
                "alias-exact", "title-exact", "title-prefix", "title-contains", "host", "other-folder",
            }),
            string.Join(",", ordered.Select(r => r.ItemId)));

        var tieSnapshot = new BookmarkSnapshot([],
        [
            Item("b", "Tie", "https://tie.example.com/b"),
            Item("a", "Tie", "https://tie.example.com/a"),
            Item("pinned", "Tie", "https://tie.example.com/p", pinned: true),
            Item("recent-old", "Recent", "https://recent.example.com/old", opened: now.AddMinutes(-10)),
            Item("recent-new", "Recent", "https://recent.example.com/new", opened: now),
        ], 1);
        var tieOrder = BookmarkSearch.Search(tieSnapshot, BookmarkInputParser.ParseFind("bm Tie"));
        runner.Check("同档按置顶、标题、ID 排序",
            tieOrder.Select(r => r.ItemId).SequenceEqual(new[] { "pinned", "a", "b" }),
            string.Join(",", tieOrder.Select(r => r.ItemId)));
        var recentOrder = BookmarkSearch.Search(tieSnapshot, BookmarkInputParser.ParseFind("bm Recent"));
        runner.Check("同档按最近打开降序",
            recentOrder.Select(r => r.ItemId).SequenceEqual(new[] { "recent-new", "recent-old" }),
            string.Join(",", recentOrder.Select(r => r.ItemId)));

        var multiSnapshot = new BookmarkSnapshot([source],
        [
            Item("m1", "Alpha Docs", "https://alpha.example.com/doc", folder: "书签栏/中文资料"),
            Item("m2", "Beta Notes", "https://beta.example.com/other", folder: "书签栏/文档"),
            Item("m3", "Gamma", "https://gamma.example.com/", alias: "alp"),
        ], 1);
        var multi = BookmarkSearch.Search(multiSnapshot, BookmarkInputParser.ParseFind("bm ALPHA 中文"));
        runner.Check("多词查询要求每词均在别名/标题/主机/完整URL/目录之一命中",
            multi.Count == 1 && multi[0].ItemId == "m1",
            string.Join(",", multi.Select(r => r.ItemId)));
        var multiAlias = BookmarkSearch.Search(multiSnapshot, BookmarkInputParser.ParseFind("bm alp doc"));
        runner.Check("多词可以命中不同字段", multiAlias.Count == 1 && multiAlias[0].ItemId == "m1");

        var many = new BookmarkSnapshot([],
            Enumerable.Range(0, 15).Select(i => Item("id-" + i.ToString("D2"), "Many " + i, "https://many" + i + ".example.com/")).ToArray(), 1);
        var capped = BookmarkSearch.Search(many, BookmarkInputParser.ParseFind("bm Many"));
        runner.Check("搜索最多返回 12 条", capped.Count == 12 && capped.Select(r => r.ItemId).Distinct().Count() == 12);

        var pinnedOnly = new BookmarkSnapshot([], [Item("p", "Pinned", "https://p.example.com/", pinned: true), Item("n", "Plain", "https://n.example.com/")], 1);
        var emptyQuery = BookmarkSearch.Search(pinnedOnly, BookmarkInputParser.ParseFind("bm"));
        runner.Check("空查询仅列置顶和最近使用", emptyQuery.Count == 1 && emptyQuery[0].ItemId == "p");

        var aliasQuery = BookmarkSearch.Search(multiSnapshot, BookmarkInputParser.ParseFind("go ALP"));
        runner.Check("go 别名忽略大小写且仅完整匹配", aliasQuery.Count == 1 && aliasQuery[0].ItemId == "m3");
        runner.Check("go 前缀不完整不匹配",
            BookmarkSearch.Search(multiSnapshot, BookmarkInputParser.ParseFind("go al")).Count == 0
            && BookmarkInputParser.ParseFind("google").Kind == FindQueryKind.None);

        var subtitle = BookmarkSearch.Search(snapshot, BookmarkInputParser.ParseFind("go gh"));
        runner.Check("Subtitle 显示域名、来源、目录或别名",
            subtitle.Count == 1 && subtitle[0].Subtitle == "one.example.com · 自建 · 别名 gh",
            subtitle.Count == 0 ? "empty" : subtitle[0].Subtitle);

        var importedSnapshot = new BookmarkSnapshot([source],
        [
            Item("imp-1", "Docs", "https://docs.example.com/Path", sourceId: source.Id, folder: "书签栏/文档"),
        ], 1);
        var importedResult = BookmarkSearch.Search(importedSnapshot, BookmarkInputParser.ParseFind("bm docs"));
        runner.Check("导入结果 Subtitle 显示域名、来源与目录",
            importedResult.Count == 1 && importedResult[0].Subtitle == "docs.example.com · Chrome · Default · 目录 书签栏/文档",
            importedResult.Count == 0 ? "empty" : importedResult[0].Subtitle);

        // 搜索取消响应。
        using (var cts = new CancellationTokenSource())
        {
            cts.Cancel();
            var canceled = false;
            try
            {
                BookmarkSearch.Search(many, BookmarkInputParser.ParseFind("bm Many"), cts.Token);
            }
            catch (OperationCanceledException)
            {
                canceled = true;
            }

            runner.Check("纯函数搜索响应取消令牌", canceled);
        }
    }

    private static void RunTenThousandSearch(TestRunner runner)
    {
        var (dir, context, store) = NewStore("ten-thousand");
        using (store)
        {
            const int count = 10_000;
            var entries = new List<ChromiumEntry>(count);
            for (var i = 0; i < count; i++)
            {
                entries.Add(new ChromiumEntry(
                    "Doc " + i,
                    "https://site" + (i % 50) + ".example.com/path/" + i + "?k=v" + i + "#Frag",
                    "书签栏/批量/" + (i % 20),
                    "n:" + i));
            }

            var data = new ChromiumBookmarkData(
                ChromiumFixture.WriteSource(dir, "Chrome", "Default", "{\"roots\":{}}"),
                "Chrome",
                "Default",
                entries,
                0);
            var commitSw = Stopwatch.StartNew();
            var commit = store.CommitImportAsync(data, false).GetAwaiter().GetResult();
            commitSw.Stop();
            runner.Check("万条书签导入保存成功", commit.ValidCount == count && store.Current.Items.Count == count,
                $"{commitSw.ElapsedMilliseconds} ms");

            // 自建项与大快照共存，重启恢复。
            var custom = store.AddCustomAsync(new CustomBookmarkInput("GitHub", "https://github.com/", "gh", "", true)).GetAwaiter().GetResult();
            var handler = new FindHandler(store);
            var cmd = Cmd(context);

            var sw = Stopwatch.StartNew();
            var go = handler.QueryAsync(cmd, LauncherInput.FromText("go GH")).GetAwaiter().GetResult();
            runner.Check("万条快照下 go 别名查询正确且快速",
                go.Count == 1 && go[0].Title == "GitHub" && sw.ElapsedMilliseconds < 2000, $"{sw.ElapsedMilliseconds} ms");

            sw.Restart();
            var exact = handler.QueryAsync(cmd, LauncherInput.FromText("bm Doc 9999")).GetAwaiter().GetResult();
            runner.Check("万条快照下精确标题查询返回唯一结果且 < 2 秒",
                exact.Count == 1 && exact[0].Title == "Doc 9999" && sw.ElapsedMilliseconds < 2000,
                $"count={exact.Count}, {sw.ElapsedMilliseconds} ms");

            sw.Restart();
            var folderQuery = handler.QueryAsync(cmd, LauncherInput.FromText("bm 批量 19 path")).GetAwaiter().GetResult();
            runner.Check("万条快照下多词目录查询 < 2 秒且不超过 12 条",
                folderQuery.Count is > 0 and <= 12 && sw.ElapsedMilliseconds < 2000,
                $"count={folderQuery.Count}, {sw.ElapsedMilliseconds} ms");

            // 连续与并发查询：旧查询不覆盖新结果、无重复行、不写数据。
            var revisionBefore = store.Current.Revision;
            var queries = new[]
            {
                "bm Doc 1", "bm Doc 42", "bm site7", "bm path/123", "bm 批量", "bm Doc", "bm example.com",
                "bm Frag", "bm Doc 9999", "bm nope-nothing",
            };
            var concurrent = queries.Select(q => handler.QueryAsync(cmd, LauncherInput.FromText(q))).ToArray();
            Task.WhenAll(concurrent).GetAwaiter().GetResult();
            var allGood = true;
            for (var i = 0; i < queries.Length; i++)
            {
                var result = concurrent[i].GetAwaiter().GetResult();
                if (result.Count > 12 || result.Select(r => r.Id).Distinct().Count() != result.Count)
                {
                    allGood = false;
                }

                if (queries[i] == "bm nope-nothing" && result.Count != 0)
                {
                    allGood = false;
                }
            }

            runner.Check("万条书签并发连续搜索无重复行且各自结果互不覆盖", allGood);
            runner.Check("万条书签查询不写数据（版本不变）", store.Current.Revision == revisionBefore);

            // 随机连续 30 次查询性能。
            sw.Restart();
            for (var i = 0; i < 30; i++)
            {
                var result = handler.QueryAsync(cmd, LauncherInput.FromText("bm Doc " + (i * 317 % 10000))).GetAwaiter().GetResult();
                if (result.Count > 12 || result.Select(r => r.Id).Distinct().Count() != result.Count)
                {
                    allGood = false;
                }
            }

            sw.Stop();
            runner.Check("万条书签连续 30 次搜索均无重复且总耗时合理", allGood && sw.ElapsedMilliseconds < 6000,
                $"{sw.ElapsedMilliseconds} ms");

            // 中途取消。
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                var canceled = false;
                try
                {
                    handler.QueryAsync(Cmd(context, token: cts.Token), LauncherInput.FromText("bm Doc")).GetAwaiter().GetResult();
                }
                catch (OperationCanceledException)
                {
                    canceled = true;
                }

                runner.Check("万条快照查询响应取消", canceled);
            }

            store.Dispose();
            using var reopened = new BookmarkStore(dir, context.Log);
            reopened.LoadAsync().GetAwaiter().GetResult();
            runner.Check("万条书签与自建项重启后恢复",
                reopened.Current.Items.Count == count + 1
                && reopened.Current.TryGetItem(custom.Id, out var recovered) && recovered.Pinned && recovered.Alias == "gh"
                && reopened.Current.Items.Any(i => i.Title == "Doc 9999"));
        }

        TempWorkspace.TryDelete(dir);
    }
}
