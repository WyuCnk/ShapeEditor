namespace ShapeEditor.Presentation.Styling;

/// <summary>
/// 竖式图 / 导出图里单元格字形使用的语言。
///
/// <para>
/// 中文：普通形状「图」、晶体「晶」；English：普通形状 <c>S</c>、晶体 <c>c</c>。
/// 空格两种模式都不画字。
/// </para>
/// <para>
/// <b>顶针不参与语言切换</b>：竖式图 / 导出图里顶针统一画成
/// 「白色格底 + 居中的黑色竖条」，不画中文「顶」也不画 English「P」。
/// 只有文字行（短代码 / 字母行）仍用中性的 <c>P</c>。
/// </para>
/// </summary>
public enum GlyphLanguage
{
    /// <summary>中文汉字字形。</summary>
    Chinese,

    /// <summary>短代码字母字形。</summary>
    English
}
