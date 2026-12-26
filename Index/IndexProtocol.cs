// 索引服务的命名管道协议编解码。线上服务由 Pulse 提供，本文件只负责与它字节级兼容：
// 与 jimmgreen/pulse 的 src/ipc/protocol.h、src/index/index_protocol.h 对齐：
//   帧 = 16 字节头 { u32 magic, u32 type, u32 request_id, u32 payload_size } + payload
//   payload = 小端、无对齐的字段序列；string := u32 字符数（不含结尾）+ UTF-16LE 数据
namespace Index.Protocol;

public static class IndexWire
{
    /// <summary>'PIDX'，索引服务的 magic。</summary>
    public const uint IndexMagic = 0x58444950;

    /// <summary>Pulse 索引服务的管道名（外部契约，不可改）。</summary>
    public const string PipeName = "PulseIndex";

    public const int HeaderSize = 16;

    public const uint MaxRequestPayload = 256 * 1024;

    public const uint MaxResponsePayload = 48 * 1024 * 1024;

    public const int SearchPageCap = 100_000;

    public enum MessageType : uint
    {
        ReqStatus = 1,
        ReqSearch = 2,
        ReqVolumes = 3,
        ReqChangeLease = 4,
        ReqChangeSummaries = 5,
        ReqChangeDetails = 6,
        RspStatus = 101,
        RspSearch = 102,
        RspVolumes = 103,
        RspChangeLease = 104,
        RspChangeSummaries = 105,
        RspChangeDetails = 106,
    }

    public enum ResultSort : uint
    {
        Index = 0,
        Name = 1,
        Size = 2,
        Mtime = 3,
    }

    [Flags]
    public enum QueryFlags : uint
    {
        None = 0,
        Rank = 1,
        FoldersOnly = 2,
        SortDesc = 4,
        Subscribe = 8,
    }

    public readonly record struct Header(uint Magic, uint Type, uint RequestId, uint PayloadSize);

    public static Header ReadHeader(ReadOnlySpan<byte> source)
    {
        var magic = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(source);
        var type = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(source[4..]);
        var id = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(source[8..]);
        var size = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(source[12..]);
        return new Header(magic, type, id, size);
    }

    public static void WriteHeader(Span<byte> destination, uint type, uint requestId, uint payloadSize, uint magic = IndexMagic)
    {
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(destination, magic);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(destination[4..], type);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(destination[8..], requestId);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(destination[12..], payloadSize);
    }
}

internal sealed class PayloadWriter
{
    private readonly MemoryStream _buffer = new(256);

    public void PutU32(uint value)
    {
        Span<byte> scratch = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(scratch, value);
        _buffer.Write(scratch);
    }

    public void PutU64(ulong value)
    {
        Span<byte> scratch = stackalloc byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(scratch, value);
        _buffer.Write(scratch);
    }

    /// <summary>写入 UTF-16LE 字符串：u32 字符数 + 数据（不含结尾）。</summary>
    public void PutString(string? value)
    {
        value ??= string.Empty;
        PutU32((uint)value.Length);
        if (value.Length == 0)
        {
            return;
        }

        Span<byte> scratch = stackalloc byte[value.Length * 2];
        for (var i = 0; i < value.Length; i++)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(scratch[(i * 2)..], value[i]);
        }

        _buffer.Write(scratch);
    }

    public byte[] ToArray() => _buffer.ToArray();

    public int Length => (int)_buffer.Length;
}

internal ref struct PayloadReader
{
    private readonly ReadOnlySpan<byte> _data;
    private int _offset;

    public PayloadReader(ReadOnlySpan<byte> data)
    {
        _data = data;
        _offset = 0;
    }

    public int Remaining => _data.Length - _offset;

    public bool GetU32(out uint value)
    {
        if (Remaining < 4)
        {
            value = 0;
            return false;
        }

        value = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(_data[_offset..]);
        _offset += 4;
        return true;
    }

    public bool GetU64(out ulong value)
    {
        if (Remaining < 8)
        {
            value = 0;
            return false;
        }

        value = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(_data[_offset..]);
        _offset += 8;
        return true;
    }

    public bool GetString(out string value)
    {
        value = string.Empty;
        if (!GetU32(out var length))
        {
            return false;
        }

        var bytes = (long)length * 2;
        if (bytes > Remaining)
        {
            return false;
        }

        var span = _data.Slice(_offset, (int)bytes);
        var chars = new char[length];
        for (var i = 0; i < length; i++)
        {
            chars[i] = (char)System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(span[(i * 2)..]);
        }

        value = new string(chars);
        _offset += (int)bytes;
        return true;
    }
}
