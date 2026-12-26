using System.Text;
using System.Text.Json;
using Avalonia.Styling;
using Avalonia.Threading;
using XTools.Contracts;

namespace BookmarksProbe;

internal sealed class ProbePluginContext : IPluginContext
{
    private readonly ProbeStorage _storage = new();
    private readonly ProbeLogger _log = new();

    public ProbePluginContext(string pluginId, string? dataDirectory = null, string? pluginDirectory = null)
    {
        PluginId = pluginId;
        PluginDirectory = pluginDirectory ?? AppContext.BaseDirectory;
        DataDirectory = dataDirectory ?? TempWorkspace.CreateDirectory("data");
    }

    public string PluginId { get; }

    public string PluginDirectory { get; }

    public string DataDirectory { get; }

    public IPluginStorage Storage => _storage;

    public IPluginLogger Log => _log;

    public Version HostVersion => new(3, 2, 0);

    public IReadOnlyList<string> LogMessages
    {
        get
        {
            lock (_log.Messages)
            {
                return _log.Messages.ToArray();
            }
        }
    }

    private sealed class ProbeStorage : IPluginStorage
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

        public string? Get(string key) => _values.TryGetValue(key, out var value) ? value : null;

        public void Set(string key, string? value)
        {
            if (value is null)
            {
                _values.Remove(key);
            }
            else
            {
                _values[key] = value;
            }
        }

        public bool Remove(string key) => _values.Remove(key);

        public IReadOnlyDictionary<string, string> GetAll() => _values;
    }

    private sealed class ProbeLogger : IPluginLogger
    {
        public List<string> Messages { get; } = new();

        public void Debug(string message)
        {
            lock (Messages)
            {
                Messages.Add("[DBG] " + message);
            }
        }

        public void Info(string message)
        {
            lock (Messages)
            {
                Messages.Add("[INF] " + message);
            }
        }

        public void Warn(string message)
        {
            lock (Messages)
            {
                Messages.Add("[WRN] " + message);
            }
        }

        public void Error(string message, Exception? exception = null)
        {
            lock (Messages)
            {
                Messages.Add("[ERR] " + message);
            }
        }
    }
}

internal static class TempWorkspace
{
    private static readonly object Gate = new();

    public static string Root { get; } = CreateRoot();

    public static string CreateDirectory(string label)
    {
        var path = Path.Combine(Root, label + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    public static string CreateFile(string label, string content)
    {
        var path = Path.Combine(CreateDirectory(label), "file.txt");
        File.WriteAllText(path, content, new UTF8Encoding(false));
        return path;
    }

    public static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
            else if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static string CreateRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "bookmarks-probe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }
}

internal sealed class ProbeDispatcher : IUiDispatcher
{
    public bool CheckAccess() => Dispatcher.UIThread.CheckAccess();

    public void Post(Action action) => Dispatcher.UIThread.Post(action);

    public Task InvokeAsync(Action action) => Dispatcher.UIThread.InvokeAsync(action).GetTask();
}

internal sealed class ProbeLayoutContext : ILayoutContext
{
    private readonly CancellationTokenSource _cts = new();

    public ProbeLayoutContext(IPluginContext plugin, IUiDispatcher dispatcher, string commandId = "manage")
    {
        Plugin = plugin;
        Dispatcher = dispatcher;
        CommandId = commandId;
    }

    public IPluginContext Plugin { get; }

    public string CommandId { get; }

    public CancellationToken CancellationToken => _cts.Token;

    public IUiDispatcher Dispatcher { get; }

    public CommandAction? CloseAction { get; private set; }

    public LauncherInput? HandoffInput { get; private set; }

    public void Close(CommandAction action) => CloseAction = action;

    public void SetSearchInput(LauncherInput? input) => HandoffInput = input;

    public void Cancel()
    {
        try
        {
            _cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }
}

internal static class ChromiumFixture
{
    public static Dictionary<string, object?> Url(
        string name,
        string url,
        string? guid = null,
        string? id = null)
    {
        var node = new Dictionary<string, object?>
        {
            ["type"] = "url",
            ["name"] = name,
            ["url"] = url,
        };
        if (guid is not null)
        {
            node["guid"] = guid;
        }

        if (id is not null)
        {
            node["id"] = id;
        }

        return node;
    }

    public static Dictionary<string, object?> Folder(
        string name,
        IEnumerable<Dictionary<string, object?>> children,
        string? guid = null,
        string? id = null)
    {
        var node = new Dictionary<string, object?>
        {
            ["type"] = "folder",
            ["name"] = name,
            ["children"] = children.ToList(),
        };
        if (guid is not null)
        {
            node["guid"] = guid;
        }

        if (id is not null)
        {
            node["id"] = id;
        }

        return node;
    }

    public static string Build(Dictionary<string, object?> roots)
    {
        var document = new Dictionary<string, object?>
        {
            ["checksum"] = "probe-fixture",
            ["roots"] = roots,
            ["version"] = 1,
        };
        return JsonSerializer.Serialize(document, new JsonSerializerOptions { WriteIndented = true, MaxDepth = 512 });
    }

    public static Dictionary<string, object?> StandardChrome()
    {
        var sharedFolder = Folder("嵌套目录", [
            Url("共享文档", "https://docs.example.com/Shared/Guide?Q=1#Top", "11111111-1111-1111-1111-111111111111", "12"),
            Url("目录搜索目标", "https://docs.example.com/Shared/Second", "11111111-1111-1111-1111-111111111112", "121"),
        ], "11111111-1111-1111-1111-111111110002", "11");

        var devFolder = Folder("开发", [
            Url("GitHub", "https://github.com/", "11111111-1111-1111-1111-111111111113", "13"),
            Url("A Path", "https://example.com/A", "11111111-1111-1111-1111-111111111114", "14"),
            Url("Query One", "https://example.com/Page?q=One#Intro", "11111111-1111-1111-1111-111111111115", "15"),
            Url("", "https://EmptyTitle.example.com/Path", "11111111-1111-1111-1111-111111111116", "16"),
            Url("No identity", "https://fallback.example.com/One", null, null),
            Url("Bad JS", "javascript:alert(1)", "11111111-1111-1111-1111-111111111117", "17"),
            Url("Bad File", "file:///C:/secret.txt", "11111111-1111-1111-1111-111111111118", "18"),
            Url("Bad Data", "data:text/html,hi", "11111111-1111-1111-1111-111111111119", "19"),
            Url("Bad UserInfo", "https://user:pass@example.com/private", "11111111-1111-1111-1111-111111111120", "20"),
            Url("Bad Backslash", "https://example.com\\bad", "11111111-1111-1111-1111-111111111121", "21"),
            Url("Bad Control", "https://example.com/\u0001bad", "11111111-1111-1111-1111-111111111122", "22"),
        ], "11111111-1111-1111-1111-111111110003", "10");

        var bar = Folder("书签栏", [Folder("中文资料", [sharedFolder], "11111111-1111-1111-1111-111111110001", "2"), devFolder], "11111111-1111-1111-1111-111111110000", "1");
        var other = Folder("其他书签", [
            Url("Lower A Path", "https://example.com/a", "11111111-1111-1111-1111-111111111123", "30"),
        ], "11111111-1111-1111-1111-111111120000", "3");
        var synced = Folder("移动设备书签", [], "11111111-1111-1111-1111-111111130000", "4");

        return new Dictionary<string, object?>
        {
            ["bookmark_bar"] = bar,
            ["other"] = other,
            ["synced"] = synced,
        };
    }

    public static Dictionary<string, object?> StandardEdge()
    {
        var sharedFolder = Folder("嵌套目录", [
            Url("共享文档 Edge", "https://docs.example.com/Shared/Guide?Q=1#Top", "22222222-2222-2222-2222-222222222221", "42"),
            Url("Query Two", "https://example.com/Page?q=two#Intro", "22222222-2222-2222-2222-222222222222", "43"),
        ], "22222222-2222-2222-2222-222222222220", "41");

        var bar = Folder("收藏夹栏", [
            Folder("中文资料", [sharedFolder], "22222222-2222-2222-2222-222222222210", "40"),
            Folder("工作", [
                Url("Docs Home", "https://docs.example.com/", "22222222-2222-2222-2222-222222222223", "44"),
            ], "22222222-2222-2222-2222-222222222211", "45"),
        ], "22222222-2222-2222-2222-222222222200", "46");

        return new Dictionary<string, object?>
        {
            ["bookmark_bar"] = bar,
            ["other"] = Folder("其他收藏夹", [], "22222222-2222-2222-2222-222222222230", "47"),
        };
    }

    public static string WriteChromeFile(string baseDir, string relativePath, string json)
    {
        var path = Path.Combine(baseDir, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, json, new UTF8Encoding(false));
        return Path.GetFullPath(path);
    }

    public static string WriteSource(string baseDir, string product, string profile, string json)
    {
        var relative = product switch
        {
            "Chrome" => Path.Combine("Google", "Chrome", "User Data", profile, "Bookmarks"),
            "Edge" => Path.Combine("Microsoft", "Edge", "User Data", profile, "Bookmarks"),
            _ => Path.Combine("Other", product, profile, "Bookmarks"),
        };
        return WriteChromeFile(baseDir, relative, json);
    }
}
