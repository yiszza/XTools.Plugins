using System.Runtime.InteropServices;

namespace IconPacks.Gallery.Services;

internal sealed class SvgUnionException : Exception
{
    internal SvgUnionException(int errorCode, string nativeMessage, string? inputPath = null)
        : base(BuildMessage(errorCode, nativeMessage, inputPath))
    {
        ErrorCode = errorCode;
        NativeMessage = nativeMessage;
    }

    internal int ErrorCode { get; }

    internal string NativeMessage { get; }

    private static string BuildMessage(int errorCode, string message, string? inputPath)
    {
        var location = string.IsNullOrEmpty(inputPath) ? string.Empty : $"{inputPath}: ";
        return $"{location}svg_union error {errorCode}: {message}";
    }
}

/// <summary>
/// svg_union.dll 互操作：把 SVG 中的形状转路径、描边转轮廓并执行布尔并集，返回纯 d 字符串。
/// 使用显式 NativeLibrary.Load/Free 而非 DllImport，确保插件卸载时能释放 Windows DLL 文件锁。
/// 释放前通过 _activeCalls 等待正在执行的转换与内存释放完成，避免 FreeLibrary 时仍有代码在原生库内运行。
/// </summary>
internal sealed class SvgUnionConverter : IDisposable
{
    private const string LibraryName = "svg_union.dll";
    private const int ErrorCapacity = 1024;

    [UnmanagedFunctionPointer(CallingConvention.Winapi, CharSet = CharSet.Unicode)]
    private delegate int ConvertFileNative(
        [MarshalAs(UnmanagedType.LPWStr)] string inputPath,
        out IntPtr pathData,
        IntPtr errorBuffer,
        uint errorCapacity);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void FreeStringNative(IntPtr value);

    private readonly object _sync = new();
    private readonly string? _pluginDirectory;
    private IntPtr _libraryHandle;
    private ConvertFileNative? _convertFile;
    private FreeStringNative? _stringFree;
    private int _activeCalls;
    private bool _disposed;

    public SvgUnionConverter(string? pluginDirectory)
    {
        _pluginDirectory = string.IsNullOrWhiteSpace(pluginDirectory) ? null : pluginDirectory;
    }

    public static bool IsSvgFile(string? path) =>
        !string.IsNullOrWhiteSpace(path)
        && string.Equals(Path.GetExtension(path), ".svg", StringComparison.OrdinalIgnoreCase);

    public string ConvertFile(string inputPath) => ConvertWithViewBox(inputPath).PathData;

    internal (string PathData, SvgViewBox? ViewBox) ConvertWithViewBox(string inputPath)
    {
        if (string.IsNullOrWhiteSpace(inputPath))
        {
            throw new ArgumentException("SVG path is required.", nameof(inputPath));
        }

        var fullPath = Path.GetFullPath(inputPath.Trim());
        if (!IsSvgFile(fullPath))
        {
            throw new ArgumentException("Only .svg files are supported.", nameof(inputPath));
        }

        ConvertFileNative convert;
        FreeStringNative free;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            EnsureLoadedLocked();
            convert = _convertFile!;
            free = _stringFree!;
            _activeCalls++;
        }

        try
        {
            var pathData = ConvertCore(fullPath, convert, free);
            var viewBox = SvgViewBox.TryRead(fullPath);
            return (viewBox?.PreserveCanvas(pathData) ?? pathData, viewBox);
        }
        finally
        {
            lock (_sync)
            {
                _activeCalls--;
                if (_activeCalls == 0)
                {
                    Monitor.PulseAll(_sync);
                }
            }
        }
    }

    private static string ConvertCore(string fullPath, ConvertFileNative convert, FreeStringNative free)
    {
        var errorBuffer = Marshal.AllocHGlobal(ErrorCapacity * sizeof(char));
        try
        {
            Marshal.WriteInt16(errorBuffer, 0, 0);
            var result = convert(fullPath, out var pathDataPointer, errorBuffer, (uint)ErrorCapacity);
            if (result != 0)
            {
                var message = Marshal.PtrToStringUni(errorBuffer) ?? "unknown native error";
                if (pathDataPointer != IntPtr.Zero)
                {
                    free(pathDataPointer);
                }

                throw new SvgUnionException(result, message, fullPath);
            }

            try
            {
                var pathData = pathDataPointer != IntPtr.Zero
                    ? Marshal.PtrToStringUTF8(pathDataPointer)
                    : null;
                if (string.IsNullOrWhiteSpace(pathData))
                {
                    throw new SvgUnionException(result, "native result is empty", fullPath);
                }

                return pathData;
            }
            finally
            {
                if (pathDataPointer != IntPtr.Zero)
                {
                    free(pathDataPointer);
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(errorBuffer);
        }
    }

    private void EnsureLoadedLocked()
    {
        if (_libraryHandle != IntPtr.Zero)
        {
            return;
        }

        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(_pluginDirectory))
        {
            candidates.Add(Path.Combine(_pluginDirectory, LibraryName));
        }

        candidates.Add(Path.Combine(AppContext.BaseDirectory, LibraryName));
        if (!string.IsNullOrEmpty(typeof(SvgUnionConverter).Assembly.Location))
        {
            candidates.Add(Path.Combine(Path.GetDirectoryName(typeof(SvgUnionConverter).Assembly.Location)!, LibraryName));
        }

        IntPtr handle = IntPtr.Zero;
        foreach (var candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(candidate))
            {
                continue;
            }

            try
            {
                handle = NativeLibrary.Load(candidate);
                if (handle != IntPtr.Zero)
                {
                    break;
                }
            }
            catch (Exception ex)
            {
                throw new DllNotFoundException($"Failed to load {LibraryName} from plugin directory.", ex);
            }
        }

        if (handle == IntPtr.Zero)
        {
            try
            {
                handle = NativeLibrary.Load(LibraryName);
            }
            catch (Exception ex)
            {
                throw new DllNotFoundException($"{LibraryName} was not found.", ex);
            }
        }

        try
        {
            var convertPointer = NativeLibrary.GetExport(handle, "svg_union_file_pathdata");
            var freePointer = NativeLibrary.GetExport(handle, "svg_union_string_free");
            _convertFile = (ConvertFileNative)Marshal.GetDelegateForFunctionPointer(convertPointer, typeof(ConvertFileNative));
            _stringFree = (FreeStringNative)Marshal.GetDelegateForFunctionPointer(freePointer, typeof(FreeStringNative));
            _libraryHandle = handle;
        }
        catch
        {
            NativeLibrary.Free(handle);
            throw;
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            while (_activeCalls > 0)
            {
                Monitor.Wait(_sync);
            }

            if (_libraryHandle != IntPtr.Zero)
            {
                NativeLibrary.Free(_libraryHandle);
                _libraryHandle = IntPtr.Zero;
            }

            _convertFile = null;
            _stringFree = null;
        }
    }
}
