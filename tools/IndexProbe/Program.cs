using System.Security.Principal;
using Index.Client;

Console.OutputEncoding = System.Text.Encoding.UTF8;

// 第三个参数可选：把同一份报告写到文件，便于用受限令牌启动后回读。
var transcript = args.Length > 2
    ? new StreamWriter(args[2], append: false, System.Text.Encoding.UTF8) { AutoFlush = true }
    : null;

void Report(string line)
{
    Console.WriteLine(line);
    transcript?.WriteLine(line);
}

using var identity = WindowsIdentity.GetCurrent();
var principal = new WindowsPrincipal(identity);
Report($"进程权限      : {(principal.IsInRole(WindowsBuiltInRole.Administrator) ? "已提权" : "标准用户（未提权）")}");
Report($"管道可达      : {IndexPipe.IsReachable(800)}");

var needle = args.Length > 0 ? args[0] : "readme";
var limit = args.Length > 1 && int.TryParse(args[1], out var parsedLimit) ? parsedLimit : 10;
var pipeName = args.Length > 3 && !string.IsNullOrWhiteSpace(args[3]) ? args[3] : null;

Report(string.Empty);
Report($"目标管道      : {(pipeName is null ? "自动（PulseIndex）" : pipeName)}");

try
{
    var status = IndexPipe.QueryStatus(1200, pipeName);
    Report($"就绪          : {status.Ready}");
    Report($"条目数        : {status.ItemCount:N0}");
    Report($"状态文本      : {status.Text}");
    Report($"拼音旁表      : {status.PinyinReady}");
    Report($"修订号/版本   : {status.Revision} / v{status.ProtocolVersion}");
    Report($"命中管道      : {status.PipeName}");
}
catch (Exception ex)
{
    Report($"状态查询失败  : {ex.GetType().Name}: {ex.Message}");
    return 2;
}

Report(string.Empty);

try
{
    var warm = IndexPipe.Search(needle, limit: 1, timeoutMs: 2000, pipeName: pipeName);
    var page = IndexPipe.Search(needle, limit: limit, timeoutMs: 2000, pipeName: pipeName);

    Report(string.Empty);
    Report($"查询          : \"{needle}\"  命中 {page.Total:N0} 条，返回 {page.Hits.Count} 条，{page.ElapsedMs:F1} ms（首查 {warm.ElapsedMs:F1} ms）");
    Report(new string('-', 100));

    foreach (var hit in page.Hits)
    {
        var kind = hit.IsDirectory ? "[目录]" : $"[{FormatSize(hit.Size),8}]";
        Report($"{kind} {hit.Name}");
        Report($"        {hit.Path}");
    }
}
catch (Exception ex)
{
    Report($"查询失败      : {ex.GetType().Name}: {ex.Message}");
    return 3;
}

return 0;

static string FormatSize(ulong bytes) => bytes switch
{
    >= 1UL << 30 => $"{bytes / (double)(1UL << 30):F1} GB",
    >= 1UL << 20 => $"{bytes / (double)(1UL << 20):F1} MB",
    >= 1UL << 10 => $"{bytes / (double)(1UL << 10):F1} KB",
    _ => $"{bytes} B",
};
