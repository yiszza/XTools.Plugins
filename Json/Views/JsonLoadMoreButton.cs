using Avalonia.Automation;
using Avalonia.Controls;

namespace Json.Views;

internal sealed partial class JsonLoadMoreButton : UserControl
{
    public JsonLoadMoreButton(string text, string accessibleName)
    {
        InitializeComponent();
        ButtonView.Content = text;
        AutomationProperties.SetName(ButtonView, accessibleName);
    }

    public Button Button => ButtonView;

    public event EventHandler? Clicked;

    private void OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        Clicked?.Invoke(this, EventArgs.Empty);
}
