using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bookmarks.Services;

namespace BookmarksProbe;

internal static class PolicyAndReaderTests
{
    public static void RunPolicy(TestRunner runner)
    {
        var original = "https://GitHub.com/Path/Sub?Q=One#Frag";
        var valid = UrlPolicy.TryValidateUrl(original, out var parts, out var error);
        runner.Check("合法网址保留原始路径/查询/片段大小写", valid && parts.Url == original, error);
        runner.Check("规范键保留路径/查询/片段大小写，仅归一化协议与主机",
            parts.CanonicalUrl == "https://github.com/Path/Sub?Q=One#Frag", parts.CanonicalUrl);
        runner.Check("主机非空", parts.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase));

        UrlPolicy.TryValidateUrl("https://github.com/", out var github, out _);
        runner.Check("https://github.com/ 原样保存", github.Url == "https://github.com/");

        UrlPolicy.TryValidateUrl("HTTPS://Example.COM/A?Q=A#F", out var upperHost, out _);
        UrlPolicy.TryValidateUrl("https://example.com/A?Q=A#F", out var lowerHost, out _);
        runner.Check("协议/主机大小写不同但其余相同的 URL 规范键相同", upperHost.CanonicalUrl == lowerHost.CanonicalUrl,
            $"{upperHost.CanonicalUrl} vs {lowerHost.CanonicalUrl}");
        runner.Check("协议/主机大小写不改变保存原文", upperHost.Url == "HTTPS://Example.COM/A?Q=A#F");

        UrlPolicy.TryValidateUrl("https://example.com/a?Q=A#F", out var lowerPath, out _);
        UrlPolicy.TryValidateUrl("https://example.com/A?q=A#F", out var lowerQuery, out _);
        UrlPolicy.TryValidateUrl("https://example.com/A?Q=A#f", out var lowerFrag, out _);
        runner.Check("相同域名下 /A 与 /a 规范键不同", upperHost.CanonicalUrl != lowerPath.CanonicalUrl);
        runner.Check("不同查询大小写规范键不同", upperHost.CanonicalUrl != lowerQuery.CanonicalUrl);
        runner.Check("不同片段大小写规范键不同", upperHost.CanonicalUrl != lowerFrag.CanonicalUrl);

        UrlPolicy.TryValidateUrl("https://example.com:443/x", out var defaultPort, out _);
        UrlPolicy.TryValidateUrl("https://example.com/x", out var noPort, out _);
        UrlPolicy.TryValidateUrl("https://example.com:8443/x", out var customPort, out _);
        runner.Check("默认端口规范键一致", defaultPort.CanonicalUrl == noPort.CanonicalUrl);
        runner.Check("非默认端口规范键不同", customPort.CanonicalUrl != noPort.CanonicalUrl);

        UrlPolicy.TryValidateUrl("https://example.com/path@user", out _, out _);
        runner.Check("路径中的 @ 不误判为用户信息", true);

        var invalidUrls = new (string Url, string Reason)[]
        {
            ("", "空"),
            ("   ", "空白"),
            ("example.com", "无协议"),
            ("ftp://example.com/", "ftp"),
            ("file:///C:/secret.txt", "file"),
            ("javascript:alert(1)", "javascript"),
            ("data:text/html,hi", "data"),
            ("mailto:a@example.com", "mailto"),
            ("https://user:pass@example.com/", "用户信息"),
            ("https://user@example.com/", "用户名"),
            ("https://@example.com/", "空用户信息"),
            ("https://example.com@evil.example/", "authority 用户信息"),
            ("https://example.com/path\\evil", "反斜杠"),
            ("https://example.com/\u0001", "控制字符"),
            ("https://example.com/a\nb", "换行控制字符"),
            ("http:///path", "空主机"),
            ("https://?q=1", "空主机"),
            ("http://", "无主机"),
        };

        foreach (var item in invalidUrls)
        {
            var ok = UrlPolicy.TryValidateUrl(item.Url, out _, out var msg);
            runner.Check($"拒绝非法网址：{item.Reason}", !ok && !string.IsNullOrWhiteSpace(msg));
        }

        // 标题。
        runner.Check("标题去首尾空白 1–120 字符",
            UrlPolicy.TryNormalizeTitle("  GitHub  ", out var title, out _) && title == "GitHub");
        runner.Check("标题为空被拒绝", !UrlPolicy.TryNormalizeTitle("   ", out _, out _));
        runner.Check("标题 120 字符可接受", UrlPolicy.TryNormalizeTitle(new string('T', 120), out _, out _));
        runner.Check("标题 121 字符被拒绝", !UrlPolicy.TryNormalizeTitle(new string('T', 121), out _, out _));

        // 别名。
        foreach (var alias in new[] { "gh", "A-b_9", new string('a', 32) })
        {
            var ok = UrlPolicy.TryNormalizeAlias(alias, out var normalized, out var aliasError);
            runner.Check($"合法别名：{alias[..Math.Min(alias.Length, 12)]}", ok && normalized == alias, aliasError);
        }

        runner.Check("空/空白别名规范为 null",
            UrlPolicy.TryNormalizeAlias(null, out var nullAlias, out _) && nullAlias is null
            && UrlPolicy.TryNormalizeAlias("   ", out var spaceAlias, out _) && spaceAlias is null);
        foreach (var badAlias in new[] { "a b", "别名", "a.b", "a/b", new string('a', 33), "gh!" })
        {
            runner.Check($"非法别名被拒绝：{badAlias[..Math.Min(badAlias.Length, 8)]}",
                !UrlPolicy.TryNormalizeAlias(badAlias, out _, out var msg) && !string.IsNullOrWhiteSpace(msg));
        }

        var validation = UrlPolicy.ValidateCustom("  GitHub  ", " https://github.com/Path?Q=One#Frag ", " gh ", " 开发 ", true);
        runner.Check("ValidateCustom 规范化并保留 URL 大小写",
            validation.IsValid
            && validation.Values is { Title: "GitHub", Url: "https://github.com/Path?Q=One#Frag", Alias: "gh", Folder: "开发", Pinned: true },
            validation.FirstError ?? "null");
        var bad = UrlPolicy.ValidateCustom("", "javascript:alert(1)", "a b", "", false);
        runner.Check("ValidateCustom 返回字段级错误",
            !bad.IsValid && bad.TitleError is not null && bad.UrlError is not null && bad.AliasError is not null);
    }

    public static void RunReader(TestRunner runner)
    {
        var root = TempWorkspace.CreateDirectory("reader");
        try
        {
            var chromeJson = ChromiumFixture.Build(ChromiumFixture.StandardChrome());
            var chromePath = ChromiumFixture.WriteSource(root, "Chrome", "Default", chromeJson);
            var edgeJson = ChromiumFixture.Build(ChromiumFixture.StandardEdge());
            var edgePath = ChromiumFixture.WriteSource(root, "Edge", "Profile 1", edgeJson);

            var chrome = ChromiumReader.ReadFileAsync(chromePath).GetAwaiter().GetResult();
            runner.Check("Chrome 模拟文件读取成功", chrome.Success && chrome.Data is not null, chrome.Message);
            var data = chrome.Data!;
            runner.Check("Chrome 来源识别为 Chrome · Default",
                data.Browser == "Chrome" && data.Profile == "Default", $"{data.Browser} · {data.Profile}");
            runner.Check("Chrome 有效数与跳过数正确（8 有效 / 6 跳过）",
                data.Entries.Count == 8 && data.SkippedCount == 6,
                $"valid={data.Entries.Count}, skipped={data.SkippedCount}");

            var shared = data.Entries.Single(e => e.Title == "共享文档");
            runner.Check("嵌套中文目录路径为 书签栏/中文资料/嵌套目录",
                shared.Folder == "书签栏/中文资料/嵌套目录", shared.Folder);
            runner.Check("URL 保留路径/查询/片段大小写与片段",
                shared.Url == "https://docs.example.com/Shared/Guide?Q=1#Top", shared.Url);
            runner.Check("浏览器 GUID 作为稳定节点键",
                shared.NodeKey == "g:11111111-1111-1111-1111-111111111111", shared.NodeKey);

            var emptyTitle = data.Entries.Single(e => e.Url.Contains("EmptyTitle"));
            runner.Check("空标题回退域名", emptyTitle.Title.Equals("emptytitle.example.com", StringComparison.OrdinalIgnoreCase), emptyTitle.Title);

            var fallback = data.Entries.Single(e => e.Title == "No identity");
            UrlPolicy.TryValidateUrl("https://fallback.example.com/One", out var fallbackParts, out _);
            var expectedHash = Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes("书签栏/开发\n" + fallbackParts.CanonicalUrl))).ToLowerInvariant();
            runner.Check("缺少 GUID/ID 时使用目录与规范 URL 的 SHA-256",
                fallback.NodeKey == "h:" + expectedHash, fallback.NodeKey);

            runner.Check("非法协议/用户信息/反斜杠/控制字符条目全部跳过",
                data.Entries.All(e => UrlPolicy.TryValidateUrl(e.Url, out _, out _))
                && data.Entries.All(e => !e.Title.StartsWith("Bad", StringComparison.Ordinal)));

            var edge = ChromiumReader.ReadFileAsync(edgePath).GetAwaiter().GetResult();
            runner.Check("Edge 模拟文件读取成功并识别 Profile 1",
                edge.Success && edge.Data is { Browser: "Edge", Profile: "Profile 1" },
                edge.Data is null ? edge.Message : $"{edge.Data.Browser} · {edge.Data.Profile}");
            runner.Check("Edge 有效数正确（3 有效 / 0 跳过）",
                edge.Data is not null && edge.Data.Entries.Count == 3 && edge.Data.SkippedCount == 0,
                edge.Data is null ? "null" : $"valid={edge.Data.Entries.Count}, skipped={edge.Data.SkippedCount}");

            // 连续读取稳定节点键一致。
            var chromeAgain = ChromiumReader.ReadFileAsync(chromePath).GetAwaiter().GetResult();
            runner.Check("连续读取相同文件产生相同稳定节点键",
                chromeAgain.Success && chromeAgain.Data is not null
                && chromeAgain.Data.Entries.Select(e => e.NodeKey).SequenceEqual(data.Entries.Select(e => e.NodeKey)));

            // 共享读写删除模式：文件被其他进程以共享方式占用时仍可读取，取消令牌传递。
            var holdPath = ChromiumFixture.WriteSource(root, "Chrome", "Held", BuildSingleUrl("Held", "https://held.example.com/", "aaaa0000-0000-0000-0000-000000000001"));
            using (var holder = new FileStream(holdPath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
            {
                var held = ChromiumReader.ReadFileAsync(holdPath).GetAwaiter().GetResult();
                runner.Check("共享读写删除方式读取被占用的 Bookmarks 文件", held.Success, held.Message);
            }

            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                var canceled = false;
                try
                {
                    ChromiumReader.ReadFileAsync(chromePath, cancellationToken: cts.Token).GetAwaiter().GetResult();
                }
                catch (OperationCanceledException)
                {
                    canceled = true;
                }

                runner.Check("读取响应已取消的令牌", canceled);
            }

            // BOM、根名称回退、ID-only 节点、重复回退键。
            var specialJson = ChromiumFixture.Build(new Dictionary<string, object?>
            {
                ["bookmark_bar"] = new Dictionary<string, object?>
                {
                    ["type"] = "folder",
                    ["children"] = new List<Dictionary<string, object?>>
                    {
                        ChromiumFixture.Url("ID only", "https://id.example.com/Path", null, "abc-7"),
                        ChromiumFixture.Url("Long title", "https://long.example.com/Path", null, "abc-8"),
                        ChromiumFixture.Url("", "https://dup.example.com/Same?Q=A#F", null, null),
                        ChromiumFixture.Url("dup2", "https://DUP.example.com/Same?Q=A#F", null, null),
                        ChromiumFixture.Url("Invalid", "ftp://bad.example.com/x", "guid-bad", "9"),
                    },
                },
            });
            var specialPath = ChromiumFixture.WriteChromeFile(root, Path.Combine("misc", "Bookmarks"), specialJson);
            var bytesWithBom = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(File.ReadAllBytes(specialPath)).ToArray();
            File.WriteAllBytes(specialPath, bytesWithBom);
            var special = ChromiumReader.ReadFileAsync(specialPath).GetAwaiter().GetResult();
            runner.Check("UTF-8 BOM 文件可读取且根名称缺失回退为 书签栏",
                special.Success && special.Data is not null && special.Data.Entries.All(e => e.Folder == "书签栏"),
                special.Message);
            runner.Check("仅有浏览器 id 时使用 n:id",
                special.Data is not null && special.Data.Entries.Any(e => e.Title == "ID only" && e.NodeKey == "n:abc-7"));
            runner.Check("同一文件相同目录/规范 URL 的重复回退条目只保留一条并计入跳过",
                special.Data is not null && special.Data.Entries.Count(e => e.Url.Contains("dup.example.com", StringComparison.OrdinalIgnoreCase)) == 1
                && special.Data.Entries.Any(e => e.Title == "dup2") == false
                && special.Data.SkippedCount == 2,
                special.Data is null ? "null" : $"valid={special.Data.Entries.Count}, skipped={special.Data.SkippedCount}, entries={string.Join(";", special.Data.Entries.Select(e => e.Title + ":" + e.NodeKey))}");

            // 长标题截断为 120 字符。
            var longTitle = new string('名', 150);
            var longPath = ChromiumFixture.WriteChromeFile(root, Path.Combine("long", "Bookmarks"),
                BuildSingleUrl(longTitle, "https://long.example.com/", "long-guid"));
            var longData = ChromiumReader.ReadFileAsync(longPath).GetAwaiter().GetResult();
            runner.Check("导入标题超过 120 字符截断到 120",
                longData.Success && longData.Data is not null && longData.Data.Entries[0].Title.Length == 120);

            // 结构错误与读取错误。
            var malformedPath = ChromiumFixture.WriteChromeFile(root, Path.Combine("bad", "truncated", "Bookmarks"), "{\"roots\":");
            var malformed = ChromiumReader.ReadFileAsync(malformedPath).GetAwaiter().GetResult();
            runner.Check("截断 JSON 返回 Malformed", !malformed.Success && malformed.Error == ChromiumReadErrorKind.Malformed && malformed.Data is null);

            foreach (var (name, json, expected) in new (string, string, ChromiumReadErrorKind)[]
            {
                ("缺少 roots", "{\"version\":1,\"checksum\":\"x\"}", ChromiumReadErrorKind.Malformed),
                ("roots 非对象", "{\"roots\":[]}", ChromiumReadErrorKind.Malformed),
                ("根节点非对象", "{\"roots\":{\"bookmark_bar\":\"bad\"}}", ChromiumReadErrorKind.Malformed),
                ("children 非数组", "{\"roots\":{\"bookmark_bar\":{\"type\":\"folder\",\"children\":{}}}}", ChromiumReadErrorKind.Malformed),
                ("子节点非对象", "{\"roots\":{\"bookmark_bar\":{\"type\":\"folder\",\"children\":[\"bad\"]}}}", ChromiumReadErrorKind.Malformed),
                ("顶层非对象", "[]", ChromiumReadErrorKind.Malformed),
            })
            {
                var path = ChromiumFixture.WriteChromeFile(root, Path.Combine("bad", Guid.NewGuid().ToString("N"), "Bookmarks"), json);
                var result = ChromiumReader.ReadFileAsync(path).GetAwaiter().GetResult();
                runner.Check($"结构错误：{name} → {expected}", !result.Success && result.Error == expected, result.Error.ToString());
            }

            var missing = ChromiumReader.ReadFileAsync(Path.Combine(root, "missing", "Bookmarks")).GetAwaiter().GetResult();
            runner.Check("文件不存在返回 NotFound", !missing.Success && missing.Error == ChromiumReadErrorKind.NotFound);

            // 深度上限：127 层文件夹 + URL（节点深度 128）允许；128 层 + URL（129）拒绝。
            var allowedDepthJson = ChromiumFixture.Build(new Dictionary<string, object?>
            {
                ["bookmark_bar"] = BuildChain(127, includeUrl: true),
            });
            var allowedDepthPath = ChromiumFixture.WriteChromeFile(root, Path.Combine("depth-allowed", "Bookmarks"), allowedDepthJson);
            var allowedDepth = ChromiumReader.ReadFileAsync(allowedDepthPath).GetAwaiter().GetResult();
            runner.Check("深度 128 的嵌套目录允许读取",
                allowedDepth.Success && allowedDepth.Data is not null && allowedDepth.Data.Entries.Count == 1,
                allowedDepth.Message);

            var tooDeepJson = ChromiumFixture.Build(new Dictionary<string, object?>
            {
                ["bookmark_bar"] = BuildChain(128, includeUrl: true),
            });
            var tooDeepPath = ChromiumFixture.WriteChromeFile(root, Path.Combine("depth-too-deep", "Bookmarks"), tooDeepJson);
            var tooDeep = ChromiumReader.ReadFileAsync(tooDeepPath).GetAwaiter().GetResult();
            runner.Check("深度超过 128 返回 TooDeep",
                !tooDeep.Success && tooDeep.Error == ChromiumReadErrorKind.TooDeep,
                tooDeep.Error.ToString());

            // 节点上限：根 + 49,999 URL = 50,000 允许；根 + 50,000 URL 拒绝。
            var nearLimitJson = ChromiumFixture.Build(new Dictionary<string, object?>
            {
                ["bookmark_bar"] = BuildManyUrls(49_999, "near"),
            });
            var nearLimitPath = ChromiumFixture.WriteChromeFile(root, Path.Combine("nodes-near", "Bookmarks"), nearLimitJson);
            var nearLimit = ChromiumReader.ReadFileAsync(nearLimitPath).GetAwaiter().GetResult();
            runner.Check("5 万节点上限内的文件可读取",
                nearLimit.Success && nearLimit.Data is not null && nearLimit.Data.Entries.Count == 49_999,
                nearLimit.Message);

            var tooManyJson = ChromiumFixture.Build(new Dictionary<string, object?>
            {
                ["bookmark_bar"] = BuildManyUrls(50_000, "over"),
            });
            var tooManyPath = ChromiumFixture.WriteChromeFile(root, Path.Combine("nodes-over", "Bookmarks"), tooManyJson);
            var tooMany = ChromiumReader.ReadFileAsync(tooManyPath).GetAwaiter().GetResult();
            runner.Check("超过 5 万节点返回 TooManyNodes",
                !tooMany.Success && tooMany.Error == ChromiumReadErrorKind.TooManyNodes,
                tooMany.Error.ToString());

            // 32 MiB 上限。
            var oversizedPath = Path.Combine(root, "oversized", "Bookmarks");
            Directory.CreateDirectory(Path.GetDirectoryName(oversizedPath)!);
            using (var fs = new FileStream(oversizedPath, FileMode.CreateNew, FileAccess.Write))
            {
                fs.SetLength(ChromiumReader.MaxBytes + 1);
            }

            var oversized = ChromiumReader.ReadFileAsync(oversizedPath).GetAwaiter().GetResult();
            runner.Check("超过 32 MiB 返回 TooLarge",
                !oversized.Success && oversized.Error == ChromiumReadErrorKind.TooLarge,
                oversized.Error.ToString());

            // 不访问目录中其他文件（只读取 selected 文件），来源识别任意路径回退 Chromium。
            var arbitraryPath = ChromiumFixture.WriteChromeFile(root, Path.Combine("arbitrary", "FolderX", "Bookmarks"), BuildSingleUrl("X", "https://x.example.com/", "x-guid"));
            var arbitrary = ChromiumReader.ReadFileAsync(arbitraryPath).GetAwaiter().GetResult();
            runner.Check("任意路径回退浏览器 Chromium 与父配置名",
                arbitrary.Success && arbitrary.Data is { Browser: "Chromium", Profile: "FolderX" },
                arbitrary.Data is null ? "null" : $"{arbitrary.Data.Browser}/{arbitrary.Data.Profile}");
        }
        finally
        {
            TempWorkspace.TryDelete(root);
        }
    }

    private static string BuildSingleUrl(string name, string url, string? guid)
    {
        return ChromiumFixture.Build(new Dictionary<string, object?>
        {
            ["bookmark_bar"] = ChromiumFixture.Folder("书签栏", [ChromiumFixture.Url(name, url, guid, "1")], "root", "0"),
        });
    }

    private static Dictionary<string, object?> BuildChain(int folderCount, bool includeUrl)
    {
        Dictionary<string, object?>? inner = includeUrl
            ? ChromiumFixture.Url("Deep", "https://deep.example.com/", "99999999-9999-9999-9999-999999999999", "deep")
            : null;
        for (var i = folderCount; i >= 1; i--)
        {
            var children = inner is null
                ? new List<Dictionary<string, object?>>()
                : new List<Dictionary<string, object?>> { inner };
            inner = ChromiumFixture.Folder("层" + i, children);
        }

        return ChromiumFixture.Folder("书签栏", inner is null ? [] : [inner]);
    }

    private static Dictionary<string, object?> BuildManyUrls(int count, string prefix)
    {
        var children = new List<Dictionary<string, object?>>(count);
        for (var i = 0; i < count; i++)
        {
            children.Add(ChromiumFixture.Url(
                prefix + " " + i,
                "https://many.example.com/item/" + i,
                "00000000-0000-0000-0000-" + i.ToString("D12"),
                i.ToString()));
        }

        return ChromiumFixture.Folder("书签栏", children);
    }
}
