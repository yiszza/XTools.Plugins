using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Screenshot.Views;

namespace OcrProbe;

/// <summary>
/// 供用户挑选的四版 OCR 结果面板原型（A/B/C/D），严格按宿主 FluentAvalonia 皮肤与主题令牌绘制：
/// 8px 卡片 + 1px 描边、36px 图标底衬、16/12 标题说明、WinUI 原生按钮与 accent 类、40×20 开关。
/// Four OCR result-panel prototypes (A/B/C/D) rendered with the host's FluentAvalonia skin and theme tokens:
/// 8 px cards with 1 px borders, 36 px icon well, 16/12 title+description, native WinUI buttons with accent class, 40x20 switch.
/// </summary>
internal static class OcrVariants
{
    private const string BackGlyph = "\uE72B";
    private const string CopyGlyph = "\uE8C8";
    private const string PasteGlyph = "\uE77F";
    private const string OcrGlyph = "\uE8A5";
    private const string DocumentGlyph = "\uE8A5";

    private const string SampleText = "XTools 截图文字识别\nHello OCR 2026";
    private const string SourceName = "截图选区";
    private const string Desc = "从图片或截图中提取可编辑文字";
    private const string Meta = "720 × 240 · 2 行 · 2263 ms";
    private const string Status = "识别完成";

    public static Control Build(string key, OcrPalette p, Bitmap? preview) => key switch
    {
        "A" => TwoCards(p, preview),
        "B" => SingleCardRows(p, preview),
        "C" => SplitPane(p, preview),
        "D" => ResultFirst(p, preview),
        _ => throw new ArgumentOutOfRangeException(nameof(key)),
    };

    // ── A：设置页风 · 双卡片（来源卡 + 结果卡，工具栏置顶） ─────────────────────
    private static Control TwoCards(OcrPalette p, Bitmap? preview)
    {
        var sourceCard = Card(p, new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            Margin = new Thickness(14, 10, 14, 10),
            Children =
            {
                Thumb(p, preview, 64, 48, 6),
                InColumn(new StackPanel
                {
                    Spacing = 1,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(12, 0, 12, 0),
                    Children =
                    {
                        new TextBlock { Text = SourceName, FontSize = 14, FontWeight = FontWeight.SemiBold, Foreground = p.PrimaryText },
                        new TextBlock { Text = Meta, FontSize = 12, Foreground = p.TertiaryText },
                    },
                }, 1),
                InColumn(StatusChip(p, Status, p.Success), 2),
            },
        });

        var toolbar = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(16, 10, 14, 10),
            Children =
            {
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new TextBlock { Text = "识别结果", FontSize = 14, FontWeight = FontWeight.SemiBold, Foreground = p.PrimaryText, VerticalAlignment = VerticalAlignment.Center },
                        new TextBlock { Text = "2 行", FontSize = 12, Foreground = p.TertiaryText, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 0, 0) },
                    },
                },
                InColumn(new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children = { MergeSwitch(p), NativeButton(p, PasteGlyph, "粘贴到当前窗口", false), NativeButton(p, CopyGlyph, "复制文本", true) },
                }, 1),
            },
        };

        var resultCard = Card(p, new StackPanel
        {
            Children =
            {
                toolbar,
                Divider(p),
                new Border { Padding = new Thickness(16, 12, 16, 14), Child = BodyText(p, 15, 24) },
            },
        });

        return Page(p, new StackPanel { Spacing = 10, Children = { Header(p), sourceCard, resultCard } });
    }

    // ── B：单卡片 · 行式（来源行 / 结果正文 / 操作行） ─────────────────────────
    private static Control SingleCardRows(OcrPalette p, Bitmap? preview)
    {
        var sourceRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            Margin = new Thickness(14, 10, 14, 10),
            Children =
            {
                Thumb(p, preview, 44, 44, 6),
                InColumn(new StackPanel
                {
                    Spacing = 1,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(10, 0, 10, 0),
                    Children =
                    {
                        new TextBlock { Text = SourceName, FontSize = 14, FontWeight = FontWeight.SemiBold, Foreground = p.PrimaryText },
                        new TextBlock { Text = Meta, FontSize = 12, Foreground = p.TertiaryText },
                    },
                }, 1),
                InColumn(StatusChip(p, Status, p.Success), 2),
            },
        };

        var section = new StackPanel
        {
            Margin = new Thickness(16, 12, 16, 12),
            Spacing = 8,
            Children =
            {
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Children =
                    {
                        new TextBlock { Text = "识别结果", FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = p.TertiaryText, VerticalAlignment = VerticalAlignment.Center },
                        new TextBlock { Text = "2 行", FontSize = 12, Foreground = p.TertiaryText, VerticalAlignment = VerticalAlignment.Center },
                    },
                },
                BodyText(p, 15, 24),
            },
        };

        var footer = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(14, 8, 14, 8),
            Children =
            {
                new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { MergeSwitch(p) } },
                InColumn(new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children = { NativeButton(p, PasteGlyph, "粘贴到当前窗口", false), NativeButton(p, CopyGlyph, "复制文本", true) },
                }, 1),
            },
        };

        var card = Card(p, new StackPanel
        {
            Children = { sourceRow, Divider(p), section, Divider(p), footer },
        });

        return Page(p, new StackPanel { Spacing = 10, Children = { Header(p), card } });
    }

    // ── C：左右分栏 · 左来源预览 / 右结果 ────────────────────────────────────
    private static Control SplitPane(OcrPalette p, Bitmap? preview)
    {
        var previewWell = new Border
        {
            Height = 132,
            CornerRadius = new CornerRadius(6),
            Background = p.Well,
            BorderBrush = p.WellBorder,
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = preview is null
                ? new TextBlock { Text = DocumentGlyph, FontFamily = p.SymbolFont, FontSize = 20, Foreground = p.TertiaryText, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                : new Image { Source = preview, Stretch = Stretch.Uniform, Margin = new Thickness(4) },
        };

        var leftCard = Card(p, new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto"),
            Margin = new Thickness(14, 12, 14, 12),
            Children =
            {
                InRow(previewWell, 0),
                InRow(new TextBlock { Text = SourceName, FontSize = 14, FontWeight = FontWeight.SemiBold, Foreground = p.PrimaryText, Margin = new Thickness(0, 10, 0, 0) }, 1),
                InRow(new TextBlock { Text = "720 × 240 像素", FontSize = 12, Foreground = p.TertiaryText, Margin = new Thickness(0, 1, 0, 0) }, 2),
                InRow(new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        StatusChip(p, Status, p.Success),
                        new TextBlock { Text = "2263 ms", FontSize = 12, Foreground = p.TertiaryText, VerticalAlignment = VerticalAlignment.Center },
                    },
                }, 4),
            },
        });

        var rightCard = Card(p, new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto,Auto"),
            Children =
            {
                InRow(new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    Margin = new Thickness(16, 10, 16, 10),
                    Children =
                    {
                        new TextBlock { Text = "识别结果", FontSize = 14, FontWeight = FontWeight.SemiBold, Foreground = p.PrimaryText, VerticalAlignment = VerticalAlignment.Center },
                        new TextBlock { Text = "2 行", FontSize = 12, Foreground = p.TertiaryText, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 0, 0) },
                    },
                }, 0),
                InRow(Divider(p), 1),
                InRow(new Border { Padding = new Thickness(16, 12, 16, 12), MinHeight = 104, Child = BodyText(p, 15, 24) }, 2),
                InRow(Divider(p), 3),
                InRow(new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                    Margin = new Thickness(14, 8, 14, 8),
                    Children =
                    {
                        new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { MergeSwitch(p) } },
                        InColumn(new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Spacing = 8,
                            HorizontalAlignment = HorizontalAlignment.Right,
                            VerticalAlignment = VerticalAlignment.Center,
                            Children = { NativeButton(p, PasteGlyph, "粘贴到当前窗口", false), NativeButton(p, CopyGlyph, "复制文本", true) },
                        }, 1),
                    },
                }, 4),
            },
        });

        var content = new Grid { ColumnDefinitions = new ColumnDefinitions("216,10,*") };
        Grid.SetColumn(leftCard, 0);
        Grid.SetColumn(rightCard, 2);
        content.Children.Add(leftCard);
        content.Children.Add(rightCard);

        return Page(p, new StackPanel { Spacing = 10, Children = { Header(p), content } });
    }

    // ── D：结果优先 · 大文本 + 底部来源与操作 ────────────────────────────────
    private static Control ResultFirst(OcrPalette p, Bitmap? preview)
    {
        var footer = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(14, 8, 14, 8),
            Children =
            {
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        Thumb(p, preview, 24, 24, 4),
                        new TextBlock { Text = SourceName, FontSize = 12.5, Foreground = p.SecondaryText, VerticalAlignment = VerticalAlignment.Center },
                        new TextBlock { Text = Meta, FontSize = 12, Foreground = p.TertiaryText, VerticalAlignment = VerticalAlignment.Center },
                    },
                },
                InColumn(new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children = { MergeSwitch(p), NativeButton(p, PasteGlyph, "粘贴到当前窗口", false), NativeButton(p, CopyGlyph, "复制文本", true) },
                }, 1),
            },
        };

        var card = Card(p, new StackPanel
        {
            Children =
            {
                new Border { Padding = new Thickness(18, 14, 18, 14), Child = BodyText(p, 16, 26) },
                Divider(p),
                footer,
            },
        });

        return Page(p, new StackPanel { Spacing = 10, Children = { Header(p), card } });
    }

    // ── 共用控件（与 PowerDisplay / 宿主设置页同一套 Fluent 规范） ──────────────
    private static Control Page(OcrPalette p, Control content)
    {
        var root = new Border
        {
            Background = p.Page,
            Padding = new Thickness(20, 14, 20, 14),
            Child = content,
        };
        TextElement.SetFontFamily(root, new FontFamily(OcrPalette.DefaultUiFont));
        TextElement.SetFontSize(root, 14);
        return root;
    }

    private static Control Header(OcrPalette p)
    {
        var well = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(8),
            Background = p.Well,
            BorderBrush = p.WellBorder,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = OcrGlyph,
                FontFamily = p.SymbolFont,
                FontSize = 18,
                Foreground = p.AccentText,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };

        var title = new StackPanel
        {
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = "文字识别", FontSize = 16, FontWeight = FontWeight.SemiBold, Foreground = p.PrimaryText },
                new TextBlock { Text = Desc, FontSize = 12, Foreground = p.SecondaryText, Margin = new Thickness(0, 1, 0, 0) },
            },
        };

        var back = NativeButton(p, BackGlyph, "返回", false);

        return new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            Children = { well, InColumn(title, 1), InColumn(back, 2) },
        };
    }

    private static Border Card(OcrPalette p, Control child) => new()
    {
        CornerRadius = new CornerRadius(8),
        Background = p.Card,
        BorderBrush = p.CardBorder,
        BorderThickness = new Thickness(1),
        ClipToBounds = true,
        Child = child,
    };

    private static Border Divider(OcrPalette p) => new()
    {
        Height = 1,
        Margin = new Thickness(16, 0, 16, 0),
        Background = p.Divider,
        HorizontalAlignment = HorizontalAlignment.Stretch,
    };

    private static Border Thumb(OcrPalette p, Bitmap? preview, double width, double height, double radius)
    {
        Control child = preview is null
            ? new TextBlock { Text = DocumentGlyph, FontFamily = p.SymbolFont, FontSize = Math.Min(16, width * 0.36), Foreground = p.TertiaryText, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            : new Image { Source = preview, Stretch = Stretch.Uniform, Margin = new Thickness(width < 32 ? 2 : 3), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        return new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(radius),
            Background = p.Well,
            BorderBrush = p.WellBorder,
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            VerticalAlignment = VerticalAlignment.Center,
            Child = child,
        };
    }

    private static Border StatusChip(OcrPalette p, string text, IBrush dot) => new()
    {
        CornerRadius = new CornerRadius(4),
        Padding = new Thickness(8, 3, 9, 3),
        Background = p.Well,
        VerticalAlignment = VerticalAlignment.Center,
        Child = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children =
            {
                new Ellipse { Width = 6, Height = 6, Fill = dot, VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = text, FontSize = 12, Foreground = p.SecondaryText, VerticalAlignment = VerticalAlignment.Center },
            },
        },
    };

    private static TextBlock BodyText(OcrPalette p, double fontSize, double lineHeight) => new()
    {
        Text = SampleText,
        FontSize = fontSize,
        LineHeight = lineHeight,
        Foreground = p.PrimaryText,
        TextWrapping = TextWrapping.Wrap,
    };

    private static Button NativeButton(OcrPalette p, string glyph, string text, bool accent)
    {
        var button = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = glyph, FontFamily = p.SymbolFont, FontSize = 14, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = text, FontSize = 13, VerticalAlignment = VerticalAlignment.Center },
                },
            },
            Height = 32,
            Padding = new Thickness(12, 4),
            CornerRadius = new CornerRadius(4),
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (accent)
        {
            button.Classes.Add("accent");
        }

        return button;
    }

    /// <summary>
    /// 40×20 Fluent 开关 + 13 号标签（与 PowerDisplay 面板同一实现）。
    /// 40x20 Fluent switch + 13 px label (same implementation as the PowerDisplay panel).
    /// </summary>
    private static Control MergeSwitch(OcrPalette p)
    {
        var track = new Border
        {
            Width = 40,
            Height = 20,
            CornerRadius = new CornerRadius(10),
            Background = Brushes.Transparent,
            BorderBrush = p.SwitchOff,
            BorderThickness = new Thickness(1),
        };
        var thumb = new Ellipse
        {
            Width = 12,
            Height = 12,
            Fill = p.SwitchThumbOff,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(3, 0, 0, 0),
        };
        track.Child = thumb;

        var toggle = new ToggleButton
        {
            Width = 40,
            Height = 20,
            Padding = new Thickness(0),
            MinWidth = 0,
            MinHeight = 0,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
            Template = new FuncControlTemplate<ToggleButton>((_, _) => track),
        };
        toggle.IsCheckedChanged += (_, _) =>
        {
            var on = toggle.IsChecked == true;
            track.Background = on ? p.Accent : Brushes.Transparent;
            track.BorderBrush = on ? p.Accent : p.SwitchOff;
            thumb.Fill = on ? Brushes.White : p.SwitchThumbOff;
            thumb.HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            thumb.Margin = on ? new Thickness(0, 0, 4, 0) : new Thickness(3, 0, 0, 0);
        };

        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                toggle,
                new TextBlock { Text = "合并为一行", FontSize = 13, Foreground = p.PrimaryText, VerticalAlignment = VerticalAlignment.Center },
            },
        };
    }

    private static T InColumn<T>(T control, int column) where T : Control
    {
        Grid.SetColumn(control, column);
        return control;
    }

    private static T InRow<T>(T control, int row) where T : Control
    {
        Grid.SetRow(control, row);
        return control;
    }
}
