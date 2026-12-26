using Avalonia.Automation;
using Avalonia.Controls;
using Json.Localization;
using Json.Services;

namespace Json.Views;

internal sealed partial class JsonTreeRowControl : UserControl
{
    public JsonTreeRowControl(JsonTreeNode model, int depth, bool expanded)
    {
        InitializeComponent();
        Margin = new Avalonia.Thickness(depth * 14, 0, 0, 0);
        KeyText.Text = model.DisplayKey;
        TypeText.Text = model.TypeName;
        SummaryText.Text = model.Summary;
        if (model.HasChildren)
        {
            SpacerView.IsVisible = false;
            ExpanderButton.IsVisible = true;
            ExpanderButton.Content = expanded ? "▾" : "▸";
            AutomationProperties.SetName(
                ExpanderButton,
                expanded
                    ? string.Format(Strings.json_json_tree_panel_094.CurrentValue, model.DisplayKey)
                    : string.Format(Strings.json_json_tree_panel_093.CurrentValue, model.DisplayKey));
        }
        else
        {
            SpacerView.IsVisible = true;
            ExpanderButton.IsVisible = false;
        }
    }

    public Button ExpanderButton => ExpanderButtonView;

    public event EventHandler? ToggleRequested;

    private void OnExpanderClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        ToggleRequested?.Invoke(this, EventArgs.Empty);
}
