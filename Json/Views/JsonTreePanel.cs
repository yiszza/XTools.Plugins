using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Json.Services;
using Json.Localization;

namespace Json.Views;

/// <summary>
/// 右侧树视图渲染器：根节点默认展开，子节点按页加载（每页 200 项），
/// 支持展开 / 折叠与“加载更多”。渲染状态只保存节点包装，不持有 <see cref="System.Text.Json.JsonDocument"/>。
/// </summary>
internal sealed class JsonTreePanel
{
    private readonly JsonTree _tree;
    private readonly StackPanel _rows;
    private readonly ScrollViewer _scroll;
    private readonly TextBlock _emptyText;

    private NodeState? _root;

    public JsonTreePanel(JsonTree tree, StackPanel rows, ScrollViewer scroll, TextBlock emptyText)
    {
        _tree = tree;
        _rows = rows;
        _scroll = scroll;
        _emptyText = emptyText;
    }

    /// <summary>清空全部行与展开状态，但不解绑 <see cref="JsonTree"/>。</summary>
    public void Reset()
    {
        _root = null;
        _rows.Children.Clear();
        _scroll.IsVisible = true;
        _emptyText.IsVisible = false;
        _emptyText.Text = string.Empty;
    }

    /// <summary>显示无树可用的提示并清除旧行。</summary>
    public void ShowMessage(string message)
    {
        _root = null;
        _rows.Children.Clear();
        _scroll.IsVisible = false;
        _emptyText.Text = message;
        _emptyText.IsVisible = true;
    }

    /// <summary>按当前 <see cref="JsonTree"/> 根节点重建可见行；根节点默认展开第一页。</summary>
    public void RenderTree()
    {
        _rows.Children.Clear();
        var root = _tree.Root;
        if (root is null)
        {
            _root = null;
            _scroll.IsVisible = false;
            _emptyText.IsVisible = true;
            return;
        }

        if (_root is null || !ReferenceEquals(_root.Model, root))
        {
            _root = new NodeState(root, depth: 0) { IsExpanded = true };
            LoadNextPage(_root);
        }

        _scroll.IsVisible = true;
        _emptyText.IsVisible = false;
        AddRows(_root);
    }

    private void LoadNextPage(NodeState state)
    {
        if (state.Loaded && !state.HasMore)
        {
            return;
        }

        JsonTreePage page;
        try
        {
            page = _tree.GetChildren(state.Model, state.NextOffset, JsonTree.PageSize);
        }
        catch (InvalidOperationException)
        {
            Reset();
            return;
        }

        foreach (var item in page.Items)
        {
            state.Children.Add(new NodeState(item, state.Depth + 1));
        }

        state.Loaded = true;
        state.HasMore = page.HasMore;
        state.NextOffset = page.NextOffset;
    }

    private void AddRows(NodeState state)
    {
        _rows.Children.Add(CreateRow(state));
        if (!state.IsExpanded)
        {
            return;
        }

        foreach (var child in state.Children)
        {
            AddRows(child);
        }

        if (state.HasMore)
        {
            var loadMore = new JsonLoadMoreButton(
                Strings.json_json_tree_panel_096.CurrentValue,
                string.Format(Strings.json_json_tree_panel_095.CurrentValue, state.NextOffset + 1))
            {
                Margin = new Thickness(((state.Depth + 1) * 14) + 22, 0, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            var owner = state;
            loadMore.Clicked += (_, _) =>
            {
                LoadNextPage(owner);
                RenderTree();
            };
            _rows.Children.Add(loadMore);
        }
    }

    private Control CreateRow(NodeState state)
    {
        var row = new JsonTreeRowControl(state.Model, state.Depth, state.IsExpanded);
        if (state.Model.HasChildren)
        {
            var owner = state;
            row.ToggleRequested += (_, _) => Toggle(owner);
        }
        return row;
    }

    private void Toggle(NodeState state)
    {
        if (!state.Model.HasChildren)
        {
            return;
        }

        if (!state.IsExpanded)
        {
            if (!state.Loaded)
            {
                LoadNextPage(state);
            }

            state.IsExpanded = true;
        }
        else
        {
            state.IsExpanded = false;
        }

        RenderTree();
    }

    private sealed class NodeState
    {
        public NodeState(JsonTreeNode model, int depth)
        {
            Model = model;
            Depth = depth;
            HasMore = model.HasChildren;
        }

        public JsonTreeNode Model { get; }

        public int Depth { get; }

        public bool IsExpanded { get; set; }

        public bool Loaded { get; set; }

        public bool HasMore { get; set; }

        public int NextOffset { get; set; }

        public List<NodeState> Children { get; } = [];
    }
}
