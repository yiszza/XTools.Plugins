using System.IO.Compression;
using System.Text;

// 生成插件图标：圆角蓝底 + 白色放大镜（可选三条列表线）。
// 用解析式距离场 + 4x4 超采样，不依赖 System.Drawing。

var outputDirectory = args.Length > 0
    ? args[0]
    : Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "Index");

Directory.CreateDirectory(Path.Combine(outputDirectory, "icons"));

Render(Path.Combine(outputDirectory, "icon.png"), 128, list: false);
Render(Path.Combine(outputDirectory, "icons", "search.png"), 64, list: false);
Render(Path.Combine(outputDirectory, "icons", "status.png"), 64, list: true);

Console.WriteLine($"图标已写入 {outputDirectory}");

static void Render(string path, int size, bool list)
{
    const int SS = 4;
    var pixels = new byte[size * size * 4];

    var blue = (R: 37f, G: 99f, B: 235f);
    var white = (R: 255f, G: 255f, B: 255f);

    var ringCenter = (X: 0.43f, Y: 0.42f);
    const float ringRadius = 0.20f;
    const float strokeHalf = 0.045f;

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
                    var u = (x + (sx + 0.5f) / SS) / size;
                    var v = (y + (sy + 0.5f) / SS) / size;

                    if (RoundedBox(u, v, 0.5f, 0.5f, 0.5f, 0.22f) <= 0f)
                    {
                        bgCoverage += 1f;
                    }

                    var ring = MathF.Abs(Distance(u, v, ringCenter.X, ringCenter.Y) - ringRadius) - strokeHalf;
                    if (ring <= 0f)
                    {
                        fgCoverage += 1f;
                    }

                    var handle = Segment(u, v, ringCenter.X + ringRadius * 0.72f, ringCenter.Y + ringRadius * 0.72f, 0.76f, 0.76f) - 0.045f;
                    if (handle <= 0f)
                    {
                        fgCoverage += 1f;
                    }

                    if (list)
                    {
                        for (var i = 0; i < 3; i++)
                        {
                            var barY = 0.66f + i * 0.10f;
                            if (RoundedBox(u, v, 0.34f, barY, 0.13f, 0.022f) <= 0f)
                            {
                                fgCoverage += 1f;
                            }
                        }
                    }
                }
            }

            var total = SS * SS;
            var bgAlpha = bgCoverage / total;
            var fgAlpha = fgCoverage / total;

            var r = blue.R * (1 - fgAlpha) + white.R * fgAlpha;
            var g = blue.G * (1 - fgAlpha) + white.G * fgAlpha;
            var b = blue.B * (1 - fgAlpha) + white.B * fgAlpha;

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

static float Distance(float x, float y, float cx, float cy)
{
    var dx = x - cx;
    var dy = y - cy;
    return MathF.Sqrt((dx * dx) + (dy * dy));
}

static float RoundedBox(float x, float y, float cx, float cy, float halfW, float halfH, float radius = 0.06f)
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
