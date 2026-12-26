using System.Text;
using Encode.Localization;

namespace Encode.Services;

/// <summary>
/// 文本与字节互转时可选的字符集。URL 与 Unicode 转义模式固定使用 UTF-8 / UTF-16 码元，忽略此选项。
/// Character sets available for text/byte conversions. URL and Unicode escape modes are fixed to
/// UTF-8 / UTF-16 code units and ignore this option.
/// </summary>
public enum CharsetKind
{
    Utf8 = 0,
    Utf16Le = 1,
    Gbk = 2,
    Gb18030 = 3,
}

/// <summary>
/// 字符集编码工厂：所有编码器 / 解码器都显式使用异常回退，不可表示字符或非法字节会抛出异常而不是替换为问号。
/// Character set encoding factory: every encoder/decoder explicitly uses exception fallbacks so unrepresentable
/// characters or invalid bytes throw instead of silently becoming question marks or replacement characters.
/// </summary>
public static class CharsetFactory
{
    private const int Utf8CodePage = 65001;
    private const int Utf16LeCodePage = 1200;
    private const int GbkCodePage = 936;
    private const int Gb18030CodePage = 54936;

    public static string DisplayName(CharsetKind kind) => kind switch
    {
        CharsetKind.Utf8 => "UTF-8",
        CharsetKind.Utf16Le => "UTF-16LE",
        CharsetKind.Gbk => "GBK",
        CharsetKind.Gb18030 => "GB18030",
        _ => "UTF-8",
    };

    /// <summary>
    /// 创建带异常回退的编码实例。直接调用框架提供的 <see cref="CodePagesEncodingProvider.Instance"/>，
    /// 不调用 <see cref="Encoding.RegisterProvider"/>，避免把插件类型登记到进程级静态状态而影响卸载回收。
    /// Creates an encoding with exception fallbacks. Uses the framework's <see cref="CodePagesEncodingProvider.Instance"/>
    /// directly without <see cref="Encoding.RegisterProvider"/>, so no plugin type is registered in process-wide state.
    /// </summary>
    public static Encoding Create(CharsetKind kind) => kind switch
    {
        CharsetKind.Utf8 => Encoding.GetEncoding(
            Utf8CodePage,
            EncoderFallback.ExceptionFallback,
            DecoderFallback.ExceptionFallback),
        CharsetKind.Utf16Le => Encoding.GetEncoding(
            Utf16LeCodePage,
            EncoderFallback.ExceptionFallback,
            DecoderFallback.ExceptionFallback),
        CharsetKind.Gbk => CreateCodePage(GbkCodePage),
        CharsetKind.Gb18030 => CreateCodePage(Gb18030CodePage),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, Strings.encode_charset_factory_003.CurrentValue),
    };

    private static Encoding CreateCodePage(int codePage)
    {
        var encoding = CodePagesEncodingProvider.Instance.GetEncoding(
            codePage,
            EncoderFallback.ExceptionFallback,
            DecoderFallback.ExceptionFallback);
        return encoding ?? throw new NotSupportedException(string.Format(Strings.encode_charset_factory_002.CurrentValue, codePage));
    }
}
