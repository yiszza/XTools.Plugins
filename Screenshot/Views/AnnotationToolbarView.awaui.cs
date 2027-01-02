using AwAUI.UI;
using Screenshot.Capture;

namespace Screenshot.Views;

public partial class AnnotationToolbarView : Component
{
    internal AnnotationToolbarModel Model { get; set; } = null!;
    internal bool Compact { get; set; }

    internal static AwAUI.Size PanelSize(bool compact, bool longShot) =>
        compact ? new(224, 162) : new(longShot ? 482 : 446, 90);

    private string PanelStyle
    {
        get
        {
            var size = PanelSize(Compact, Model.IsLongShotVisible);
            return FormattableString.Invariant($"width: {size.Width}px; height: {size.Height}px;");
        }
    }

    private bool ShowColors => Model.CurrentTool != AnnotationTool.Mosaic;
    private bool ShowStroke => ShowColors && Model.CurrentTool != AnnotationTool.Text;
    private string SizeText => ShowStroke ? Model.Size.Value.ToString() : $"{Model.Size.Value} px";
    private string StrokeStyle => $"height: {Model.Size.Value}px; background-color: #{Model.CurrentColor.R:X2}{Model.CurrentColor.G:X2}{Model.CurrentColor.B:X2};";
    private static string? Pressed(bool? selected) => selected switch { true => "true", false => "false", null => null };

    protected override void OnMount()
    {
        base.OnMount();
        Model.RefreshRequested = RefreshView;
    }

    protected override void OnUnmount()
    {
        if (Model is not null && Model.RefreshRequested == RefreshView) Model.RefreshRequested = null;
        base.OnUnmount();
    }

    private void RefreshView() { if (IsMounted) Invalidate(); }
}
