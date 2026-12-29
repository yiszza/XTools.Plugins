using Json.Localization;

namespace Json.Services;

/// <summary>
/// 树视图的纯数据行模型。节点状态由这里维护，可视化节点全部交给 JsonEditorView.awaui 生成。
/// </summary>
internal sealed class JsonTreePanel
{
    private readonly JsonTree _tree;
    private readonly List<JsonTreeRowItem> _rows = [];
    private NodeState? _root;
    private int _nextId;

    public JsonTreePanel(JsonTree tree)
    {
        _tree = tree;
    }

    public IReadOnlyList<JsonTreeRowItem> Rows => _rows;

    public string EmptyText { get; private set; } = string.Empty;

    public bool EmptyVisible { get; private set; }

    public void Reset()
    {
        _root = null;
        _rows.Clear();
        EmptyVisible = false;
        EmptyText = string.Empty;
    }

    public void ShowMessage(string message)
    {
        _root = null;
        _rows.Clear();
        EmptyVisible = true;
        EmptyText = message;
    }

    public void RenderTree()
    {
        _rows.Clear();
        var root = _tree.Root;
        if (root is null)
        {
            _root = null;
            EmptyVisible = true;
            return;
        }

        if (_root is null || !ReferenceEquals(_root.Model, root))
        {
            _root = CreateState(root, depth: 0);
            _root.IsExpanded = true;
            LoadNextPage(_root);
        }

        EmptyVisible = false;
        EmptyText = string.Empty;
        AddRows(_root);
    }

    public void Toggle(JsonTreeRowItem row)
    {
        if (row.IsLoadMore || row.State is not { } state || !state.Model.HasChildren)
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

    public void LoadMore(JsonTreeRowItem row)
    {
        if (!row.IsLoadMore || row.State is not { } state)
        {
            return;
        }

        LoadNextPage(state);
        RenderTree();
    }

    private NodeState CreateState(JsonTreeNode model, int depth) => new(model, depth, ++_nextId);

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
            state.Children.Add(CreateState(item, state.Depth + 1));
        }

        state.Loaded = true;
        state.HasMore = page.HasMore;
        state.NextOffset = page.NextOffset;
    }

    private void AddRows(NodeState state)
    {
        var row = new JsonTreeRowItem(state);
        _rows.Add(row);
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
            _rows.Add(JsonTreeRowItem.LoadMore(state));
        }
    }

    internal sealed class NodeState
    {
        public NodeState(JsonTreeNode model, int depth, int id)
        {
            Id = id;
            Model = model;
            Depth = depth;
            HasMore = model.HasChildren;
        }

        public int Id { get; }

        public JsonTreeNode Model { get; }

        public int Depth { get; }

        public bool IsExpanded { get; set; }

        public bool Loaded { get; set; }

        public bool HasMore { get; set; }

        public int NextOffset { get; set; }

        public List<NodeState> Children { get; } = [];
    }

    internal sealed class JsonTreeRowItem
    {
        public JsonTreeRowItem(NodeState state)
            : this(state, isLoadMore: false)
        {
        }

        private JsonTreeRowItem(NodeState state, bool isLoadMore)
        {
            State = state;
            IsLoadMore = isLoadMore;
            Depth = isLoadMore ? state.Depth + 1 : state.Depth;
        }

        public bool IsLoadMore { get; }

        internal NodeState? State { get; }

        public int Depth { get; }

        public string DepthClass => $"json-depth-{Math.Min(Depth, 12)}";

        public string RowKey => IsLoadMore ? $"l-{State!.Id}-{State.NextOffset}" : $"n-{State!.Id}";

        public string RowClass => IsLoadMore ? $"json-tree-load-more {DepthClass}" : $"json-tree-row {DepthClass}";

        public string Key => IsLoadMore ? string.Empty : State!.Model.DisplayKey;

        public string TypeName => IsLoadMore ? string.Empty : State!.Model.TypeName;

        public string Summary => IsLoadMore ? string.Empty : State!.Model.Summary;

        public bool HasChildren => !IsLoadMore && State!.Model.HasChildren;

        public bool IsExpanded => !IsLoadMore && State!.IsExpanded;

        public string ExpanderGlyph => IsExpanded ? "▾" : "▸";

        public string ToggleAria => IsExpanded
            ? string.Format(Strings.json_json_tree_panel_094.CurrentValue, State!.Model.DisplayKey)
            : string.Format(Strings.json_json_tree_panel_093.CurrentValue, State!.Model.DisplayKey);

        public string LoadMoreText => Strings.json_json_tree_panel_096.CurrentValue;

        public string LoadMoreAria => string.Format(Strings.json_json_tree_panel_095.CurrentValue, (State?.NextOffset ?? 0) + 1);

        internal static JsonTreeRowItem LoadMore(NodeState state) => new(state, isLoadMore: true);
    }
}
