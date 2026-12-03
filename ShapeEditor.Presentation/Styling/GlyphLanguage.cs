namespace ShapeEditor.Presentation.Styling;

/// <summary>
/// 竖式图 / 导出图里单元格字形使用的语言。
///
/// <para>
/// 中文：普通形状「图」、顶针「顶」、晶体「晶」；
/// English：普通形状 <c>S</c>、顶针 <c>P</c>、晶体 <c>c</c>。
/// 空格两种模式都不画字。
/// </para>
/// </summary>
public enum GlyphLanguage
{
    /// <summary>中文汉字字形。</summary>
    Chinese,

    /// <summary>短代码字母字形。</summary>
    English
}
