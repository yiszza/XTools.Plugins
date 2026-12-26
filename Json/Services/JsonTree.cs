using System.Text;
using System.Text.Json;
using Json.Localization;

namespace Json.Services;

/// <summary>一页树子节点：最多 200 项，并标明是否还有后续页。</summary>
public sealed record JsonTreePage(IReadOnlyList<JsonTreeNode> Items, int Offset, bool HasMore)
{
    /// <summary>下一页的起始偏移。</summary>
    public int NextOffset => Offset + Items.Count;
}

/// <summary>
/// 按需枚举 JSON 属性与数组索引的树模型。示例节点显示键或索引、类型和摘要；
/// 对象按出现顺序枚举，重复键作为独立节点保留。此类型不持有或释放 <see cref="JsonDocument"/>。
/// </summary>
public sealed class JsonTree
{
    /// <summary>每页最多加载的子项数。</summary>
    public const int PageSize = 200;

    private JsonDocument? _document;
    private JsonTreeNode? _root;
    private long _generation;

    /// <summary>是否已绑定解析文档。</summary>
    public bool IsAttached => _document is not null && _root is not null;

    /// <summary>当前根节点；未绑定时为 <see langword="null"/>。</summary>
    public JsonTreeNode? Root => _root;

    /// <summary>绑定由本次预览持有的解析文档；重新绑定时先解除旧文档与全部旧节点。</summary>
    public void Attach(JsonDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        _generation++;
        _document = document;
        _root = new JsonTreeNode(this, _generation, document.RootElement, null, null, depth: 0, ordinal: 0, "$");
    }

    /// <summary>解绑文档并清空根节点；不会释放文档本身。</summary>
    public void Detach()
    {
        _generation++;
        _root = null;
        _document = null;
    }

    /// <summary>
    /// 枚举指定节点的子项页。每次最多返回 200 项；对象保留重复键与出现顺序。
    /// </summary>
    public JsonTreePage GetChildren(JsonTreeNode node, int offset, int count = PageSize)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (_document is null || _root is null)
        {
            throw new InvalidOperationException(Strings.json_json_tree_025.CurrentValue);
        }

        if (node.Owner != this || node.Generation != _generation)
        {
            throw new InvalidOperationException(Strings.json_json_tree_024.CurrentValue);
        }

        if (offset < 0)
        {
            offset = 0;
        }

        if (offset > node.ChildCount)
        {
            offset = node.ChildCount;
        }

        var limit = Math.Clamp(count, 1, PageSize);
        var items = new List<JsonTreeNode>(Math.Min(limit, Math.Max(0, node.ChildCount - offset)));

        switch (node.Kind)
        {
            case JsonValueKind.Object:
                var ordinal = 0;
                foreach (var property in node.Element.EnumerateObject())
                {
                    if (ordinal >= offset)
                    {
                        items.Add(new JsonTreeNode(
                            this,
                            _generation,
                            property.Value,
                            property.Name,
                            null,
                            node.Depth + 1,
                            ordinal,
                            SanitizeKey(property.Name)));
                        if (items.Count >= limit)
                        {
                            break;
                        }
                    }

                    ordinal++;
                }

                break;

            case JsonValueKind.Array:
                var end = Math.Min(node.ChildCount, offset + limit);
                for (var index = offset; index < end; index++)
                {
                    items.Add(new JsonTreeNode(
                        this,
                        _generation,
                        node.Element[index],
                        null,
                        index,
                        node.Depth + 1,
                        index,
                        $"[{index}]"));
                }

                break;
        }

        return new JsonTreePage(items, offset, offset + items.Count < node.ChildCount);
    }

    private static string SanitizeKey(string name)
    {
        if (name.IndexOfAny(['\r', '\n', '\t']) < 0)
        {
            return name;
        }

        var builder = new StringBuilder(name.Length + 4);
        foreach (var c in name)
        {
            builder.Append(c switch
            {
                '\r' => "\\r",
                '\n' => "\\n",
                '\t' => "\\t",
                _ => c.ToString(),
            });
        }

        return builder.ToString();
    }
}

/// <summary>树节点：键或索引、JSON 类型与摘要。节点仅在所属文档绑定期间有效。</summary>
public sealed class JsonTreeNode
{
    private const int MaxSummaryLength = 48;

    private readonly JsonElement _element;

    internal JsonTreeNode(
        JsonTree owner,
        long generation,
        JsonElement element,
        string? propertyName,
        int? index,
        int depth,
        int ordinal,
        string displayKey)
    {
        Owner = owner;
        Generation = generation;
        _element = element;
        PropertyName = propertyName;
        Index = index;
        Depth = depth;
        Ordinal = ordinal;
        DisplayKey = displayKey;
        Kind = element.ValueKind;
        IsContainer = Kind is JsonValueKind.Object or JsonValueKind.Array;
        TypeName = Kind switch
        {
        JsonValueKind.Object => Strings.json_json_tree_023.CurrentValue,
        JsonValueKind.Array => Strings.json_json_tree_022.CurrentValue,
        JsonValueKind.String => Strings.json_json_tree_021.CurrentValue,
        JsonValueKind.Number => Strings.json_json_tree_020.CurrentValue,
        JsonValueKind.True or JsonValueKind.False => Strings.json_json_tree_019.CurrentValue,
            JsonValueKind.Null => "null",
            _ => Strings.json_json_tree_018.CurrentValue,
        };
        ChildCount = CountChildren(element, Kind);
        Summary = BuildSummary(element, Kind, ChildCount);
    }

    internal JsonTree Owner { get; }

    internal long Generation { get; }

    internal JsonElement Element => _element;

    /// <summary>对象属性名；数组项与根节点为 <see langword="null"/>。</summary>
    public string? PropertyName { get; }

    /// <summary>数组索引；对象属性与根节点为 <see langword="null"/>。</summary>
    public int? Index { get; }

    /// <summary>用于展示的键、索引或根标记（<c>$</c>）。</summary>
    public string DisplayKey { get; }

    /// <summary>节点在父容器中的出现序号（对象按属性顺序，数组按索引）。</summary>
    public int Ordinal { get; }

    /// <summary>节点深度，根为 0。</summary>
    public int Depth { get; }

    /// <summary>JSON 值类型。</summary>
    public JsonValueKind Kind { get; }

    /// <summary>界面显示的类型名。</summary>
    public string TypeName { get; }

    /// <summary>值摘要；容器显示子项数量，原始数值字面量与转义保持不丢失。</summary>
    public string Summary { get; }

    /// <summary>是否为对象或数组。</summary>
    public bool IsContainer { get; }

    /// <summary>直接子项数量。</summary>
    public int ChildCount { get; }

    /// <summary>是否有可展开的子项。</summary>
    public bool HasChildren => ChildCount > 0;

    /// <summary>按页加载该节点的子项。</summary>
    public JsonTreePage GetChildren(int offset, int count = JsonTree.PageSize) =>
        Owner.GetChildren(this, offset, count);

    private static int CountChildren(JsonElement element, JsonValueKind kind)
    {
        if (kind == JsonValueKind.Array)
        {
            return element.GetArrayLength();
        }

        if (kind != JsonValueKind.Object)
        {
            return 0;
        }

        var count = 0;
        foreach (var _ in element.EnumerateObject())
        {
            count++;
        }

        return count;
    }

    private static string BuildSummary(JsonElement element, JsonValueKind kind, int childCount) => kind switch
    {
        JsonValueKind.Object => childCount == 0 ? "{}" : string.Format(Strings.json_json_tree_017.CurrentValue, childCount),
        JsonValueKind.Array => childCount == 0 ? "[]" : string.Format(Strings.json_json_tree_016.CurrentValue, childCount),
        JsonValueKind.String => QuoteSummary(element.GetString() ?? string.Empty),
        JsonValueKind.Number => element.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Null => "null",
        _ => "—",
    };

    private static string QuoteSummary(string value)
    {
        var builder = new StringBuilder(Math.Min(value.Length + 2, MaxSummaryLength + 4));
        builder.Append('"');
        var truncated = false;

        foreach (var c in value)
        {
            var piece = c switch
            {
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                '"' => "\\\"",
                '\\' => "\\\\",
                _ => null,
            };

            if (piece is not null)
            {
                if (builder.Length + piece.Length > MaxSummaryLength + 1)
                {
                    truncated = true;
                    break;
                }

                builder.Append(piece);
            }
            else
            {
                if (builder.Length >= MaxSummaryLength + 1)
                {
                    truncated = true;
                    break;
                }

                builder.Append(c);
            }
        }

        builder.Append(truncated ? "…\"" : "\"");
        return builder.ToString();
    }
}
