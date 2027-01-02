using System.Drawing;
using System.Numerics;
using Screenshot.Capture;
using Screenshot.Views;
using ScreenshotProbeShared;

internal static class MosaicChecks
{
    public static void Run(string outDir)
    {
        CheckFootprint();
        using var sample = new Bitmap(600, 196);
        using (var g = Graphics.FromImage(sample))
        {
            g.Clear(Color.White);
            using var label = new Font("Microsoft YaHei UI", 18, GraphicsUnit.Pixel);
            using var value = new Font("Consolas", 25, FontStyle.Bold, GraphicsUnit.Pixel);
            using var ink = new SolidBrush(Color.FromArgb(29, 47, 75));
            using var muted = new SolidBrush(Color.FromArgb(85, 101, 125));
            using var divider = new Pen(Color.FromArgb(224, 229, 239));
            string[] labels = ["订单编号", "联系邮箱", "付款金额"];
            string[] values = ["XT-2027-0131-862490", "sample.user@example.com", "¥ 128.00"];
            for (var i = 0; i < labels.Length; i++)
            {
                var y = 24 + 60 * i;
                if (i > 0) g.DrawLine(divider, 32, y - 16, 568, y - 16);
                g.DrawString(labels[i], label, muted, 32, y);
                g.DrawString(values[i], value, ink, 166, y - 2);
            }
        }

        using var editor = new AnnotationEditorModel(ImageCodec.EncodePng(sample));
        var toolbar = new AnnotationToolbarModel(editor, showLongShot: false);
        using var host = new AwaProbeHost(600, 320);
        host.MountNode(new MaskAnnotationView { Editor = editor, Toolbar = toolbar });
        toolbar.SelectTool(AnnotationTool.Mosaic);
        editor.OnPointerDown(226, 38);
        editor.OnPointerMove(340, 36);
        editor.OnPointerUp(434, 40);
        var oneStroke = editor.RenderPng();
        editor.OnPointerDown(170, 98);
        editor.OnPointerMove(234, 99);
        editor.OnPointerMove(309, 96);
        host.SaveScreenshot(Path.Combine(outDir, "screenshot-mosaic-brush.png"));
        var duringStroke = editor.RenderPng();
        editor.OnPointerUp(309, 96);
        var both = editor.RenderPng();
        TestAssert.That(duringStroke.SequenceEqual(both), "Releasing the brush should leave the rendered pixels untouched.");
        editor.OnPointerDown(181, 165);
        editor.OnPointerMove(325, 154);
        editor.CancelStroke();
        TestAssert.That(editor.RenderPng().SequenceEqual(both), "Canceled stroke changed previously painted pixels.");
        editor.Undo();
        TestAssert.That(editor.RenderPng().SequenceEqual(oneStroke), "Undo must restore the first stroke exactly.");
        toolbar.SelectTool(AnnotationTool.Pen);
        editor.OnPointerDown(32, 76);
        editor.OnPointerUp(132, 76);
        toolbar.SelectTool(AnnotationTool.Mosaic);
        editor.OnPointerDown(82, 76);
        editor.OnPointerUp(82, 76);
        using var layered = ImageCodec.DecodePng(editor.RenderPng());
        TestAssert.That(layered.GetPixel(82, 76) != layered.GetPixel(40, 76), "Brush should sample earlier annotations.");
    }

    private static void CheckFootprint()
    {
        // Every 8px cell of the checkerboard has the same mean, including clipped edge cells.
        using var source = new Bitmap(98, 74);
        for (var y = 0; y < source.Height; y++)
        for (var x = 0; x < source.Width; x++)
            source.SetPixel(x, y, (x + y) % 2 == 0 ? Color.FromArgb(220, 160, 60) : Color.FromArgb(20, 100, 220));
        using var renderer = new AnnotationRenderer(source);
        var stroke = new Annotation { Tool = AnnotationTool.Mosaic, StrokeWidth = 14, BlockSize = 8 };
        Vector2[] path = [new(0, 0), new(70, 20), new(35, 60), new(35, 12), new(92, 12), new(103, 78)];
        foreach (var point in path) stroke.Points.Add(new PointF(point.X, point.Y));
        renderer.Draw(stroke);
        using var png = ImageCodec.DecodePng(renderer.RenderPng());
        for (var y = 0; y < source.Height; y++)
        for (var x = 0; x < source.Width; x++)
        {
            var p = new Vector2(x + 0.5f, y + 0.5f);
            var expected = source.GetPixel(x, y);
            for (var i = 1; i < path.Length; i++)
            {
                var start = path[i - 1];
                var delta = path[i] - start;
                var t = Math.Clamp(Vector2.Dot(p - start, delta) / delta.LengthSquared(), 0, 1);
                if (Vector2.DistanceSquared(p, start + t * delta) <= 49)
                    expected = Color.FromArgb(120, 130, 140);
            }
            if (png.GetPixel(x, y) != expected) throw new InvalidOperationException($"Incorrect mosaic pixel at ({x}, {y}).");
        }
    }
}
