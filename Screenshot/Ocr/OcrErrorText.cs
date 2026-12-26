using Screenshot.Localization;
namespace Screenshot.Ocr;

/// <summary>
/// 图片识别失败的统一提示文案，供文字识别面板与翻译面板共用。
/// Shared user-facing hints for image recognition failures, used by both the OCR panel and the translation panel.
/// </summary>
internal static class OcrErrorText
{
    public static string Hint(Exception error) => error switch
    {
        ArgumentException => Strings.ocr_error_check_image_intact_try_another_png.CurrentValue,
        IOException or UnauthorizedAccessException => Strings.ocr_error_check_file_exists_readable.CurrentValue,
        InvalidOperationException ex when ex.Message.StartsWith("图片过大", StringComparison.Ordinal)
            || ex.Message.StartsWith("Image is too large", StringComparison.Ordinal) => ex.Message,
        _ => Strings.ocr_error_try_another_recognition_model_reopen_image.CurrentValue,
    };
}
