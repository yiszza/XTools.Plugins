using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

// Linked into each plugin so the host needs no additional UI assembly.
internal static class FluentSurface
{
    public static readonly BoxShadows Lift = BoxShadows.Parse("0 2 5 0 #10000000");

    public static void Icon(Button button, string glyph, string name, string? tip = null)
    {
        button.Content = new TextBlock
        {
            Text = glyph, FontSize = 15,
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
        };
        button.MinWidth = 0;
        button.Width = 32;
        button.Padding = new Thickness(0);
        button.HorizontalContentAlignment = HorizontalAlignment.Center;
        button.VerticalContentAlignment = VerticalAlignment.Center;
        Avalonia.Automation.AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, tip ?? name);
    }

    public static Grid Heading(string icon, Control content, IBrush fill, IBrush ink, int size = 36)
    {
        var tile = new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(8),
            VerticalAlignment = VerticalAlignment.Center, Background = fill,
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                Text = icon, FontSize = size / 2.0, Foreground = ink,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        Grid.SetColumn(content, 1);
        content.VerticalAlignment = VerticalAlignment.Center;
        return new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 10,
            Children = { tile, content },
        };
    }

    // Editors with a transparent template still need a visible keyboard focus cue.
    public static void TrackFocus(Border frame, TextBox editor, IBrush accent)
    {
        var stroke = frame.BorderBrush;
        editor.GotFocus += (_, _) => frame.BorderBrush = accent;
        editor.LostFocus += (_, _) => frame.BorderBrush = stroke;
    }
}
