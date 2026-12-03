using ShapeEditor.Core.Models;

namespace ShapeEditor.Presentation.Styling;

/// <summary>
/// 文字行（短代码 / 说明行）里的字形。
///
/// <para>
/// 中文：普通形状「图」、晶体「晶」、空位沿用调用方给的回退字符（通常是 <c>-</c>）；
/// English：<c>S / c / -</c>。
/// </para>
/// <para>
/// <b>顶针在文字行里恒为 <c>P</c></b>：字母行没办法画黑条，保持中性字母；
/// 与竖式图 / 导出图里「白底黑条、不画字」的规则互不冲突。
/// </para>
/// <para>
/// 与 <see cref="ShapeText.LetterOf"/> 的区别：后者是 Core 的短代码字母，
/// 永远返回 English 字母；这里按用户选择的语言返回展示字形（顶针例外，恒为 P）。
/// </para>
/// </summary>
public static class ShapeTextGlyphs
{
    /// <summary>文字行里顶针的固定字母。</summary>
    public const char PinLetter = 'P';

    /// <summary>
    /// 取单元格在文字行里的一个字符。
    /// 空格（以及未知类型）返回 <paramref name="fallback"/>，由调用方决定用 <c>-</c> 还是空格。
    /// 顶针在两种语言下都返回 <see cref="PinLetter"/>。
    /// </summary>
    public static char Letter(
        char fallback,
        CellType type,
        GlyphLanguage language)
    {
        if (type is CellType.Empty)
        {
            return fallback;
        }

        if (type is CellType.Pin)
        {
            return PinLetter;
        }

        if (language == GlyphLanguage.Chinese)
        {
            return type switch
            {
                CellType.Shape => '图',
                CellType.Crystal => '晶',
                _ => fallback
            };
        }

        return type switch
        {
            CellType.Shape => 'S',
            CellType.Crystal => 'c',
            _ => fallback
        };
    }

    /// <summary>
    /// 按语言生成逐层文本，第一行是最低层（与 <see cref="ShapeText.Lines"/> 一致）。
    /// </summary>
    public static IReadOnlyList<string> Lines(
        ShapeDocument document,
        GlyphLanguage language,
        int maxLines = 0)
    {
        var lines = new List<string>();

        int layers = document.LayerCount;

        for (int layer = layers - 1; layer >= 0; layer--)
        {
            if (maxLines > 0 && lines.Count >= maxLines)
            {
                break;
            }

            var builder = new System.Text.StringBuilder();

            for (int part = 0; part < document.PartCount; part++)
            {
                builder.Append(
                    Letter(
                        '-',
                        document[layer, part].Type,
                        language));
            }

            lines.Add(builder.ToString());
        }

        return lines;
    }
}
