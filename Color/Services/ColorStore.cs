using System.Text;
using System.Text.Json;
using XTools.Contracts;

namespace Color.Services;

/// <summary>
/// 默认复制格式与最近颜色历史。Storage 键：<c>format.v1</c>、<c>recent.v1</c>；损坏数据回退默认值，不影响取色。
/// Default copy format and recent color history. Storage keys: <c>format.v1</c> and <c>recent.v1</c>;
/// corrupt data falls back to defaults and never blocks color picking.
/// </summary>
internal sealed class ColorStore
{
    public const string FormatKey = "format.v1";
    public const string RecentKey = "recent.v1";
    public const int MaxRecent = 20;

    private readonly IPluginStorage _storage;
    private readonly IPluginLogger? _log;
    private readonly object _gate = new();

    public ColorStore(IPluginStorage storage, IPluginLogger? log = null)
    {
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _log = log;
    }

    public CopyFormat LoadFormat()
    {
        lock (_gate)
        {
            try
            {
                var raw = _storage.Get(FormatKey);
                if (raw is null)
                {
                    return CopyFormat.Hex;
                }

                if (ColorCodec.TryParseFormat(raw, out var format))
                {
                    return format;
                }

                _log?.Warn("默认复制格式设置损坏，已回退为 HEX。");
                return CopyFormat.Hex;
            }
            catch (Exception ex)
            {
                _log?.Warn($"读取默认复制格式失败：{ex.GetType().Name}");
                return CopyFormat.Hex;
            }
        }
    }

    public void SaveFormat(CopyFormat format)
    {
        lock (_gate)
        {
            try
            {
                _storage.Set(FormatKey, ColorCodec.FormatName(format));
            }
            catch (Exception ex)
            {
                _log?.Warn($"保存默认复制格式失败：{ex.GetType().Name}");
            }
        }
    }

    /// <summary>
    /// 读取最近颜色：最多 20 个大写 #RRGGBB，最近使用在前，自动去重并忽略损坏项。
    /// Loads recent colors: up to 20 uppercase #RRGGBB values, most recent first, deduplicated, invalid entries skipped.
    /// </summary>
    public IReadOnlyList<string> LoadRecent()
    {
        lock (_gate)
        {
            try
            {
                var raw = _storage.Get(RecentKey);
                if (string.IsNullOrWhiteSpace(raw))
                {
                    return [];
                }

                using var document = JsonDocument.Parse(raw);
                if (document.RootElement.ValueKind != JsonValueKind.Array)
                {
                    _log?.Warn("最近颜色历史损坏，已忽略。");
                    return [];
                }

                var result = new List<string>(MaxRecent);
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var element in document.RootElement.EnumerateArray())
                {
                    if (element.ValueKind != JsonValueKind.String)
                    {
                        continue;
                    }

                    var normalized = NormalizeHex(element.GetString());
                    if (normalized is null)
                    {
                        continue;
                    }

                    if (seen.Add(normalized))
                    {
                        result.Add(normalized);
                        if (result.Count == MaxRecent)
                        {
                            break;
                        }
                    }
                }

                return result;
            }
            catch (JsonException)
            {
                _log?.Warn("最近颜色历史损坏，已忽略。");
                return [];
            }
            catch (Exception ex)
            {
                _log?.Warn($"读取最近颜色历史失败：{ex.GetType().Name}");
                return [];
            }
        }
    }

    /// <summary>
    /// 记录一次成功复制：大写 #RRGGBB，去重置顶，最多保留 20 个。
    /// Records a successful copy: uppercase #RRGGBB, deduplicated and moved to front, at most 20 entries.
    /// </summary>
    public IReadOnlyList<string> AddRecent(RgbColor color)
    {
        var hex = color.Hex;
        lock (_gate)
        {
            var list = LoadRecentUnlocked();
            list.RemoveAll(item => string.Equals(item, hex, StringComparison.Ordinal));
            list.Insert(0, hex);
            if (list.Count > MaxRecent)
            {
                list.RemoveRange(MaxRecent, list.Count - MaxRecent);
            }

            SaveRecentUnlocked(list);
            return list;
        }
    }

    public IReadOnlyList<string> ClearRecent()
    {
        lock (_gate)
        {
            try
            {
                _storage.Set(RecentKey, "[]");
            }
            catch (Exception ex)
            {
                _log?.Warn($"清空最近颜色历史失败：{ex.GetType().Name}");
            }

            return [];
        }
    }

    private List<string> LoadRecentUnlocked()
    {
        var raw = _storage.Get(RecentKey);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(raw);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var result = new List<string>(MaxRecent);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var element in document.RootElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var normalized = NormalizeHex(element.GetString());
                if (normalized is not null && seen.Add(normalized))
                {
                    result.Add(normalized);
                    if (result.Count == MaxRecent)
                    {
                        break;
                    }
                }
            }

            return result;
        }
        catch (JsonException)
        {
            _log?.Warn("最近颜色历史损坏，已忽略。");
            return [];
        }
        catch (Exception ex)
        {
            _log?.Warn($"读取最近颜色历史失败：{ex.GetType().Name}");
            return [];
        }
    }

    private void SaveRecentUnlocked(List<string> list)
    {
        try
        {
            var builder = new StringBuilder();
            builder.Append('[');
            for (var i = 0; i < list.Count; i++)
            {
                if (i > 0)
                {
                    builder.Append(',');
                }

                builder.Append('"').Append(list[i]).Append('"');
            }

            builder.Append(']');
            _storage.Set(RecentKey, builder.ToString());
        }
        catch (Exception ex)
        {
            _log?.Warn($"保存最近颜色历史失败：{ex.GetType().Name}");
        }
    }

    /// <summary>
    /// 只接受 #RRGGBB（大小写不敏感），返回大写形式；其他内容视为损坏项。
    /// Accepts only #RRGGBB (case-insensitive) and returns uppercase; anything else is treated as corrupt.
    /// </summary>
    internal static string? NormalizeHex(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var trimmed = value.Trim();
        if (trimmed.Length != 7 || trimmed[0] != '#')
        {
            return null;
        }

        for (var i = 1; i < trimmed.Length; i++)
        {
            var c = trimmed[i];
            var isHex = c is (>= '0' and <= '9') or (>= 'a' and <= 'f') or (>= 'A' and <= 'F');
            if (!isHex)
            {
                return null;
            }
        }

        return trimmed.ToUpperInvariant();
    }
}
