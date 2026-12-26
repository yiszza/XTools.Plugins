using XTools.Contracts;
using Index.Services;
using Index.Client;
using Index.Protocol;

namespace Index.Handlers;

/// <summary>
/// 结果命令：把搜索框文本送到索引服务，返回文件名命中。
/// 宿主给 2 秒预算，这里按 800ms 收敛，超时就返回空列表而不是拖慢搜索框。
/// </summary>
internal sealed class FileSearchHandler : IResultsCommandHandler, IInputMatcher
{
    public bool IsFallback => true;

    public bool CanMatch(LauncherInput input) => !string.IsNullOrWhiteSpace(input.Text);

    private const int ResultLimit = 24;
    private const int QueryTimeoutMs = 800;
    private static readonly string[] CommandPrefixes =
    [
        "filename", "全盘搜索", "搜索文件", "找文件", "search", "files", "file", "find", "文件",
    ];

    private readonly IPluginContext _plugin;

    private readonly FileTypeIcons _icons;

    public FileSearchHandler(IPluginContext plugin)
    {
        _plugin = plugin;
        _icons = new FileTypeIcons(plugin.PluginDirectory);
    }

    public Task<IReadOnlyList<CommandResultItem>> QueryAsync(CommandContext context, LauncherInput input)
    {
        var text = input.Text;
        if (text.Length == 0 || context.CancellationToken.IsCancellationRequested)
        {
            return Task.FromResult<IReadOnlyList<CommandResultItem>>([]);
        }

        text = StripCommandPrefix(text.Trim());
        if (text.Length == 0)
        {
            return Task.FromResult<IReadOnlyList<CommandResultItem>>([]);
        }

        // 宿主匹配时最多取 256 字符；查询本身就按这个上限截断，避免超长输入。
        if (text.Length > 256)
        {
            text = text[..256];
        }

        try
        {
            var page = IndexPipe.Search(
                text,
                limit: ResultLimit,
                timeoutMs: QueryTimeoutMs,
                cancellationToken: context.CancellationToken);
            if (page.Hits.Count == 0)
            {
                return Task.FromResult<IReadOnlyList<CommandResultItem>>([]);
            }

            var items = new List<CommandResultItem>(page.Hits.Count);
            foreach (var hit in page.Hits)
            {
                if (context.CancellationToken.IsCancellationRequested)
                {
                    break;
                }

                items.Add(new CommandResultItem
                {
                    Id = hit.Path,
                    Title = hit.Name,
                    Subtitle = BuildSubtitle(hit),
                    Icon = _icons.Get(hit),
                });
            }

            return Task.FromResult<IReadOnlyList<CommandResultItem>>(items);
        }
        catch (OperationCanceledException)
        {
            return Task.FromResult<IReadOnlyList<CommandResultItem>>([]);
        }
        catch (IndexServiceUnavailableException ex)
        {
            _plugin.Log.Warn($"索引不可用：{ex.Message}");
            return Task.FromResult<IReadOnlyList<CommandResultItem>>([]);
        }
        catch (Exception ex)
        {
            _plugin.Log.Error("文件搜索失败。", ex);
            return Task.FromResult<IReadOnlyList<CommandResultItem>>([]);
        }
    }

    private static string StripCommandPrefix(string text)
    {
        foreach (var prefix in CommandPrefixes)
        {
            if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                && (text.Length == prefix.Length || char.IsWhiteSpace(text[prefix.Length])))
            {
                return text[prefix.Length..].Trim();
            }
        }

        return text;
    }

    public Task<CommandAction> ActivateAsync(CommandContext context, LauncherInput input, string itemId)
    {
        // itemId 就是完整路径；宿主只把本批次返回的 Id 回传，无需额外编码。
        return Task.FromResult<CommandAction>(new CommandAction.OpenPath(itemId));
    }

    private static string BuildSubtitle(IndexHit hit)
    {
        // 索引条目可能没有大小（目录或未采集），为 0 时不显示，避免出现 "· 0 B"。
        return hit.IsDirectory || hit.Size == 0
            ? hit.Path
            : $"{hit.Path}  ·  {FormatSize(hit.Size)}";
    }

    private static string FormatSize(ulong bytes) => bytes switch
    {
        >= 1UL << 30 => $"{bytes / (double)(1UL << 30):F1} GB",
        >= 1UL << 20 => $"{bytes / (double)(1UL << 20):F1} MB",
        >= 1UL << 10 => $"{bytes / (double)(1UL << 10):F1} KB",
        _ => $"{bytes} B",
    };
}
