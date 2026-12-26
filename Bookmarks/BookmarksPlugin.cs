using XTools.Contracts;
using Bookmarks.Services;
using Bookmarks.Views;
using Bookmarks.Localization;

namespace Bookmarks;

/// <summary>
/// 网页快开与书签插件入口：初始化时一次性加载本机书签库，提供查找书签（results）与管理网址（ui）两个命令处理器。
/// </summary>
public sealed class BookmarksPlugin : IPlugin
{
    private IPluginContext? _context;
    private BookmarkStore? _store;
    private bool _disposed;

    public BookmarksPlugin()
    {
    }

    public async Task InitializeAsync(IPluginContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(BookmarksPlugin));
        }

        if (_store is not null)
        {
            throw new InvalidOperationException(Strings.bookmarks_bookmarks_plugin_003.CurrentValue);
        }

        var store = new BookmarkStore(context.DataDirectory, context.Log);
        try
        {
            await store.LoadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            store.Dispose();
            throw;
        }

        if (_disposed)
        {
            store.Dispose();
            throw new ObjectDisposedException(nameof(BookmarksPlugin));
        }

        _store = store;
        _context = context;
        context.Log.Info(
            $"书签插件已初始化：来源数={store.Current.Sources.Count}，条目数={store.Current.Items.Count}。");
    }

    public IReadOnlyDictionary<string, ICommandHandler> GetHandlers()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(BookmarksPlugin));
        }

        var store = _store ?? throw new InvalidOperationException(Strings.bookmarks_bookmarks_plugin_002.CurrentValue);
        if (_context is null)
        {
            throw new InvalidOperationException(Strings.bookmarks_bookmarks_plugin_001.CurrentValue);
        }

        return new Dictionary<string, ICommandHandler>(StringComparer.Ordinal)
        {
            ["find"] = new FindHandler(store),
            ["manage"] = new ManageHandler(store),
        };
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;
        var store = _store;
        _store = null;
        _context = null;
        store?.Dispose();
        return ValueTask.CompletedTask;
    }
}

internal sealed class FindHandler : IResultsCommandHandler, IInputMatcher
{
    public bool CanMatch(LauncherInput input) => BookmarkInputParser.IsFindCommand(input.Text);

    private readonly BookmarkStore _store;

    public FindHandler(BookmarkStore store)
    {
        _store = store;
    }

    public Task<IReadOnlyList<CommandResultItem>> QueryAsync(CommandContext context, LauncherInput input)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);
        var cancellationToken = context.CancellationToken;
        cancellationToken.ThrowIfCancellationRequested();

        if (!input.IsTextOnly)
        {
            return Task.FromResult<IReadOnlyList<CommandResultItem>>([]);
        }

        var query = BookmarkInputParser.ParseFind(input.Text);
        if (query.Kind == FindQueryKind.None)
        {
            return Task.FromResult<IReadOnlyList<CommandResultItem>>([]);
        }

        var results = BookmarkSearch.Search(_store.Current, query, cancellationToken);
        var items = new List<CommandResultItem>(results.Count);
        foreach (var result in results)
        {
            cancellationToken.ThrowIfCancellationRequested();
            items.Add(new CommandResultItem
            {
                Id = result.ResultId,
                Title = result.Title,
                Subtitle = result.Subtitle,
            });
        }

        return Task.FromResult<IReadOnlyList<CommandResultItem>>(items.AsReadOnly());
    }

    public Task<CommandAction> ActivateAsync(CommandContext context, LauncherInput input, string itemId)
    {
        ArgumentNullException.ThrowIfNull(context);
        return BookmarkActivator.ActivateAsync(_store, itemId, context.CancellationToken);
    }
}

internal sealed class ManageHandler : IUiCommandHandler, IInputMatcher
{
    public bool CanMatch(LauncherInput input) => BookmarkInputParser.IsManageCommand(input.Text);

    private readonly BookmarkStore _store;

    public ManageHandler(BookmarkStore store)
    {
        _store = store;
    }

    public ILayout? CreateLayout(ILayoutContext context, LauncherInput input)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (input is null || !input.IsTextOnly)
        {
            return null;
        }

        var command = BookmarkInputParser.ParseManage(input.Text);
        if (!command.IsMatch)
        {
            return null;
        }

        return new BookmarksLayout(context, _store, command);
    }
}
