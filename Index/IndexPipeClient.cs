// 索引服务的管道客户端。每个查询开一条短连接：本地命名管道握手约 1ms，
// 换来的是无需在插件里维护「帧 → 请求」的多路复用状态；查询超时直接关管道即取消。
using System.Buffers;
using System.Diagnostics;
using System.IO.Pipes;
using Index.Protocol;

namespace Index.Client;

public sealed record IndexHit(string Path, string Name, bool IsDirectory, ulong Size, ulong MTime);

public sealed record SearchPage(IReadOnlyList<IndexHit> Hits, uint Total, ulong Revision, double ElapsedMs, string PipeName);

public sealed record IndexStatus(bool Ready, uint ItemCount, string Text, bool PinyinReady, ulong Revision, int ProtocolVersion, string PipeName);

public sealed class IndexServiceUnavailableException : Exception
{
    public IndexServiceUnavailableException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

public static class IndexPipe
{
    private const int DefaultConnectMs = 800;

    /// <summary>管道是否存在且能接受连接；不发送任何请求。</summary>
    public static bool IsReachable(int timeoutMs = DefaultConnectMs)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", IndexWire.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            pipe.Connect(timeoutMs);
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>请求 RSP_IDX_STATUS：就绪标志、条目数、状态文本与索引修订号。</summary>
    public static IndexStatus QueryStatus(
        int timeoutMs = 1200,
        string? pipeName = null,
        CancellationToken cancellationToken = default)
    {
        var deadline = Stopwatch.StartNew();
        using var session = PipeSession.Open(timeoutMs, pipeName, cancellationToken);
        session.Send(IndexWire.MessageType.ReqStatus, requestId: 0, Array.Empty<byte>(), cancellationToken);

        while (deadline.ElapsedMilliseconds < timeoutMs)
        {
            var frame = session.ReadFrame((int)(timeoutMs - deadline.ElapsedMilliseconds), cancellationToken);
            if (frame is null)
            {
                break;
            }

            var (header, payload) = frame.Value;
            if (header.Type != (uint)IndexWire.MessageType.RspStatus)
            {
                continue;
            }

            var reader = new PayloadReader(payload);
            if (!reader.GetU32(out var ready) || !reader.GetU32(out var count) || !reader.GetString(out var text))
            {
                throw new IndexServiceUnavailableException("状态帧解析失败。");
            }

            var pinyinReady = reader.GetU32(out var pinyinFlag) && pinyinFlag == 1;
            var version = 0;
            ulong revision = 0;
            if (reader.GetU64(out var rev) && reader.GetU32(out var ver))
            {
                revision = rev;
                version = (int)ver;
            }

            return new IndexStatus(ready != 0, count, text, pinyinReady, revision, version, session.PipeName);
        }

        throw new IndexServiceUnavailableException("索引服务未在超时内返回状态。");
    }

    /// <summary>
    /// 文件名搜索。返回第一页；服务端在 ranked 过滤搜索时可能先发 partial 页，
    /// 因此在总数为正但命中为空时再等一小段时间取后续帧。
    /// </summary>
    public static SearchPage Search(
        string needle,
        int limit = 48,
        int offset = 0,
        string pathPrefix = "",
        bool rank = true,
        bool foldersOnly = false,
        IndexWire.ResultSort sort = IndexWire.ResultSort.Index,
        bool sortDesc = false,
        int timeoutMs = 1500,
        string? pipeName = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(needle);

        if (needle.Length > 4096)
        {
            needle = needle[..4096];
        }

        limit = Math.Clamp(limit, 1, IndexWire.SearchPageCap);

        var flags = IndexWire.QueryFlags.None;
        if (rank)
        {
            flags |= IndexWire.QueryFlags.Rank;
        }

        if (foldersOnly)
        {
            flags |= IndexWire.QueryFlags.FoldersOnly;
        }

        if (sortDesc)
        {
            flags |= IndexWire.QueryFlags.SortDesc;
        }

        var writer = new PayloadWriter();
        writer.PutU32((uint)flags);
        writer.PutU32((uint)sort);
        writer.PutU32((uint)limit);
        writer.PutU32((uint)offset);
        writer.PutString(needle);
        writer.PutString(pathPrefix);
        writer.PutU64(0);

        var payload = writer.ToArray();
        if (payload.Length > IndexWire.MaxRequestPayload)
        {
            throw new ArgumentException("查询载荷超过 256 KiB 上限。", nameof(needle));
        }

        const uint requestId = 1;
        var clock = Stopwatch.StartNew();
        using var session = PipeSession.Open(timeoutMs, pipeName, cancellationToken);
        session.Send(IndexWire.MessageType.ReqSearch, requestId, payload, cancellationToken);

        (uint total, List<IndexHit> hits, ulong revision)? best = null;
        while (clock.ElapsedMilliseconds < timeoutMs)
        {
            var frame = session.ReadFrame((int)(timeoutMs - clock.ElapsedMilliseconds), cancellationToken);
            if (frame is null)
            {
                break;
            }

            var (header, data) = frame.Value;
            if (header.Type != (uint)IndexWire.MessageType.RspSearch || header.RequestId != requestId)
            {
                continue;
            }

            var parsed = ParseSearchPayload(data);
            if (parsed is null)
            {
                continue;
            }

            best = parsed;
            if (parsed.Value.hits.Count > 0 || parsed.Value.total == 0)
            {
                break;
            }

            // 总数为正但页面为空：等服务端补发的精确页，给 200ms 宽限。
            var grace = Math.Min(200, (int)(timeoutMs - clock.ElapsedMilliseconds));
            if (grace <= 0)
            {
                break;
            }
        }

        if (best is null)
        {
            throw new IndexServiceUnavailableException("索引服务未在超时内返回结果。");
        }

        return new SearchPage(best.Value.hits, best.Value.total, best.Value.revision, clock.Elapsed.TotalMilliseconds, session.PipeName);
    }

    private static (uint total, List<IndexHit> hits, ulong revision)? ParseSearchPayload(ReadOnlySpan<byte> payload)
    {
        var reader = new PayloadReader(payload);
        if (!reader.GetU32(out var total) || !reader.GetU32(out var hitCount))
        {
            return null;
        }

        if (hitCount > IndexWire.SearchPageCap)
        {
            return null;
        }

        var hits = new List<IndexHit>((int)hitCount);
        for (var i = 0; i < hitCount; i++)
        {
            if (!reader.GetString(out var path) ||
                !reader.GetString(out var name) ||
                !reader.GetU32(out var flags) ||
                !reader.GetU32(out var sizeLo) ||
                !reader.GetU32(out var sizeHi) ||
                !reader.GetU32(out var mtimeLo) ||
                !reader.GetU32(out var mtimeHi))
            {
                return null;
            }

            var size = ((ulong)sizeHi << 32) | sizeLo;
            var mtime = ((ulong)mtimeHi << 32) | mtimeLo;
            hits.Add(new IndexHit(path, name, (flags & 1) != 0, size, mtime));
        }

        ulong revision = 0;
        reader.GetU64(out revision);
        return (total, hits, revision);
    }

    private sealed class PipeSession : IDisposable
    {
        private readonly NamedPipeClientStream _pipe;

        private PipeSession(NamedPipeClientStream pipe, string pipeName)
        {
            _pipe = pipe;
            PipeName = pipeName;
        }

        public string PipeName { get; }

        public static PipeSession Open(
            int connectTimeoutMs,
            string? pipeName = null,
            CancellationToken cancellationToken = default)
        {
            var name = pipeName ?? IndexWire.PipeName;
            var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);

            try
            {
                pipe.ConnectAsync(Math.Clamp(connectTimeoutMs, 50, 5000), cancellationToken)
                    .GetAwaiter()
                    .GetResult();
                return new PipeSession(pipe, name);
            }
            catch (OperationCanceledException)
            {
                pipe.Dispose();
                throw;
            }
            catch (UnauthorizedAccessException ex)
            {
                pipe.Dispose();
                throw new IndexServiceUnavailableException(
                    $"无权访问索引服务（\\\\.\\pipe\\{name}）。请检查 Pulse 索引服务的管道权限。", ex);
            }
            catch (Exception ex) when (ex is TimeoutException or IOException)
            {
                pipe.Dispose();
                throw new IndexServiceUnavailableException(
                    $"未找到索引服务（\\\\.\\pipe\\{name}）。请确认 Pulse 索引服务正在运行。", ex);
            }
        }

        public void Send(
            IndexWire.MessageType type,
            uint requestId,
            ReadOnlySpan<byte> payload,
            CancellationToken cancellationToken = default)
        {
            var frame = new byte[IndexWire.HeaderSize + payload.Length];
            IndexWire.WriteHeader(frame, (uint)type, requestId, (uint)payload.Length);
            payload.CopyTo(frame.AsSpan(IndexWire.HeaderSize));
            _pipe.WriteAsync(frame.AsMemory(), cancellationToken).AsTask().GetAwaiter().GetResult();
            _pipe.FlushAsync(cancellationToken).GetAwaiter().GetResult();
        }

        public (IndexWire.Header Header, byte[] Payload)? ReadFrame(
            int timeoutMs,
            CancellationToken cancellationToken = default)
        {
            if (timeoutMs <= 0)
            {
                return null;
            }

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(timeoutMs);

            try
            {
                var header = new byte[IndexWire.HeaderSize];
                if (!ReadExactly(header, cts.Token))
                {
                    return null;
                }

                var parsed = IndexWire.ReadHeader(header);
                if (parsed.Magic != IndexWire.IndexMagic || parsed.PayloadSize > IndexWire.MaxResponsePayload)
                {
                    return null;
                }

                if (parsed.PayloadSize == 0)
                {
                    return (parsed, Array.Empty<byte>());
                }

                var payload = new byte[parsed.PayloadSize];
                return ReadExactly(payload, cts.Token) ? (parsed, payload) : null;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return null;
            }
            catch (IOException)
            {
                return null;
            }
        }

        private bool ReadExactly(byte[] buffer, CancellationToken cancellationToken)
        {
            var read = 0;
            while (read < buffer.Length)
            {
                var got = _pipe.ReadAsync(buffer.AsMemory(read), cancellationToken).AsTask().GetAwaiter().GetResult();
                if (got <= 0)
                {
                    return false;
                }

                read += got;
            }

            return true;
        }

        public void Dispose() => _pipe.Dispose();
    }
}
