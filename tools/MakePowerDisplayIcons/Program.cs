using System.IO.Compression;
using System.Text;

// 生成 PowerDisplay 插件图标：圆角蓝底 + 白色亮度图形（太阳 / 上下箭头 / 滑杆）。
// 与 MakeIcons 一样用解析式距离场 + 4x4 超采样，不依赖 System.Drawing。
// Generates the PowerDisplay icons: rounded blue tile with a white brightness glyph (sun / chevrons / contrast circle).
// Uses analytic signed-distance fields + 4x4 supersampling like MakeIcons and needs no System.Drawing.

var outputDirectory = args.Length > 0
    ? args[0]
    : Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "PowerDisplay");

Directory.CreateDirectory(Path.Combine(outputDirectory, "icons"));

Render(Path.Combine(outputDirectory, "icon.png"), 128, Glyph.Sun);
Render(Path.Combine(outputDirectory, "icons", "panel.png"), 64, Glyph.Sun);
Render(Path.Combine(outputDirectory, "icons", "up.png"), 64, Glyph.ChevronUp);
Render(Path.Combine(outputDirectory, "icons", "down.png"), 64, Glyph.ChevronDown);
Render(Path.Combine(outputDirectory, "icons", "quick.png"), 64, Glyph.Slider);

Console.WriteLine($"图标已写入 {outputDirectory}");

static void Render(string path, int size, Glyph glyph)
{
    const int SS = 4;
    var pixels = new byte[size * size * 4];

    var top = (R: 79f, G: 141f, B: 248f);
    var bottom = (R: 37f, G: 99f, B: 235f);
    var white = (R: 255f, G: 255f, B: 255f);

    for (var y = 0; y < size; y++)
    {
        for (var x = 0; x < size; x++)
        {
            var bgCoverage = 0f;
            var fgCoverage = 0f;

            for (var sy = 0; sy < SS; sy++)
            {
                for (var sx = 0; sx < SS; sx++)
                {
                    var u = (x + ((sx + 0.5f) / SS)) / size;
                    var v = (y + ((sy + 0.5f) / SS)) / size;

                    if (RoundedBox(u, v, 0.5f, 0.5f, 0.5f, 0.5f, 0.22f) <= 0f)
                    {
                        bgCoverage += 1f;
                    }

                    if (InsideGlyph(glyph, u, v))
                    {
                        fgCoverage += 1f;
                    }
                }
            }

            var total = SS * SS;
            var bgAlpha = bgCoverage / total;
            var fgAlpha = fgCoverage / total;
            var t = (y + 0.5f) / size;
            var bgR = top.R + ((bottom.R - top.R) * t);
            var bgG = top.G + ((bottom.G - top.G) * t);
            var bgB = top.B + ((bottom.B - top.B) * t);

            var r = (bgR * (1 - fgAlpha)) + (white.R * fgAlpha);
            var g = (bgG * (1 - fgAlpha)) + (white.G * fgAlpha);
            var b = (bgB * (1 - fgAlpha)) + (white.B * fgAlpha);

            var offset = ((y * size) + x) * 4;
            pixels[offset] = (byte)Math.Clamp(r, 0, 255);
            pixels[offset + 1] = (byte)Math.Clamp(g, 0, 255);
            pixels[offset + 2] = (byte)Math.Clamp(b, 0, 255);
            pixels[offset + 3] = (byte)Math.Clamp(bgAlpha * 255f, 0, 255);
        }
    }

    File.WriteAllBytes(path, EncodePng(pixels, size, size));
    Console.WriteLine($"  {Path.GetFileName(path)}  {new FileInfo(path).Length} B");
}

static bool InsideGlyph(Glyph glyph, float u, float v)
{
    switch (glyph)
    {
        case Glyph.Sun:
            if (Distance(u, v, 0.5f, 0.5f) - 0.135f <= 0f)
            {
                return true;
            }

            for (var i = 0; i < 8; i++)
            {
                var angle = i * MathF.PI / 4f;
                var cos = MathF.Cos(angle);
                var sin = MathF.Sin(angle);
                var x1 = 0.5f + (cos * 0.205f);
                var y1 = 0.5f + (sin * 0.205f);
                var x2 = 0.5f + (cos * 0.33f);
                var y2 = 0.5f + (sin * 0.33f);
                if (Segment(u, v, x1, y1, x2, y2) - 0.04f <= 0f)
                {
                    return true;
                }
            }

            return false;

        case Glyph.ChevronUp:
            return Segment(u, v, 0.5f - 0.21f, 0.5f + 0.10f, 0.5f, 0.5f - 0.14f) - 0.055f <= 0f
                || Segment(u, v, 0.5f, 0.5f - 0.14f, 0.5f + 0.21f, 0.5f + 0.10f) - 0.055f <= 0f;

        case Glyph.ChevronDown:
            return Segment(u, v, 0.5f - 0.21f, 0.5f - 0.10f, 0.5f, 0.5f + 0.14f) - 0.055f <= 0f
                || Segment(u, v, 0.5f, 0.5f + 0.14f, 0.5f + 0.21f, 0.5f - 0.10f) - 0.055f <= 0f;

        case Glyph.Slider:
            // 水平滑轨（给滑块圆点留出缺口）+ 圆形滑钮。
            var knob = Distance(u, v, 0.62f, 0.5f);
            if (knob - 0.095f <= 0f)
            {
                return true;
            }

            return Segment(u, v, 0.24f, 0.5f, 0.76f, 0.5f) - 0.035f <= 0f && MathF.Abs(u - 0.62f) > 0.135f;
    }

    return false;
}

static float Distance(float x, float y, float cx, float cy)
{
    var dx = x - cx;
    var dy = y - cy;
    return MathF.Sqrt((dx * dx) + (dy * dy));
}

static float RoundedBox(float x, float y, float cx, float cy, float halfW, float halfH, float radius)
{
    var dx = MathF.Abs(x - cx) - (halfW - radius);
    var dy = MathF.Abs(y - cy) - (halfH - radius);
    var ax = MathF.Max(dx, 0f);
    var ay = MathF.Max(dy, 0f);
    return MathF.Sqrt((ax * ax) + (ay * ay)) + MathF.Min(MathF.Max(dx, dy), 0f) - radius;
}

static float Segment(float x, float y, float x1, float y1, float x2, float y2)
{
    var vx = x2 - x1;
    var vy = y2 - y1;
    var wx = x - x1;
    var wy = y - y1;
    var t = Math.Clamp(((wx * vx) + (wy * vy)) / ((vx * vx) + (vy * vy)), 0f, 1f);
    var dx = wx - (vx * t);
    var dy = wy - (vy * t);
    return MathF.Sqrt((dx * dx) + (dy * dy));
}

static byte[] EncodePng(byte[] rgba, int width, int height)
{
    using var output = new MemoryStream();
    output.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);

    var header = new byte[13];
    WriteBigEndian(header, 0, width);
    WriteBigEndian(header, 4, height);
    header[8] = 8;
    header[9] = 6;
    WriteChunk(output, "IHDR", header);

    using var raw = new MemoryStream();
    for (var y = 0; y < height; y++)
    {
        raw.WriteByte(0);
        raw.Write(rgba, y * width * 4, width * 4);
    }

    using var compressed = new MemoryStream();
    using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
    {
        raw.Position = 0;
        raw.CopyTo(zlib);
    }

    WriteChunk(output, "IDAT", compressed.ToArray());
    WriteChunk(output, "IEND", []);
    return output.ToArray();
}

static void WriteChunk(Stream stream, string type, byte[] data)
{
    var length = new byte[4];
    WriteBigEndian(length, 0, data.Length);
    stream.Write(length);

    var typeBytes = Encoding.ASCII.GetBytes(type);
    stream.Write(typeBytes);
    stream.Write(data);

    var crc = Crc32([.. typeBytes, .. data]);
    var crcBytes = new byte[4];
    WriteBigEndian(crcBytes, 0, unchecked((int)crc));
    stream.Write(crcBytes);
}

static void WriteBigEndian(byte[] buffer, int offset, int value)
{
    buffer[offset] = (byte)(value >> 24);
    buffer[offset + 1] = (byte)(value >> 16);
    buffer[offset + 2] = (byte)(value >> 8);
    buffer[offset + 3] = (byte)value;
}

static uint Crc32(byte[] data)
{
    var table = new uint[256];
    for (uint i = 0; i < 256; i++)
    {
        var c = i;
        for (var k = 0; k < 8; k++)
        {
            c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
        }

        table[i] = c;
    }

    var crc = 0xFFFFFFFFu;
    foreach (var b in data)
    {
        crc = table[(crc ^ b) & 0xFF] ^ (crc >> 8);
    }

    return crc ^ 0xFFFFFFFFu;
}

internal enum Glyph
{
    Sun,
    ChevronUp,
    ChevronDown,
    Slider,
}
