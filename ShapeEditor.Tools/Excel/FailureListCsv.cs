using System.Globalization;
using System.Text;
using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Config;

namespace ShapeEditor.Tools.Excel;

/// <summary>
/// 失败清单 CSV 读取器（配合 FailureReportExcelWriter 使用）。
///
/// 之所以放在 Tools 而不是 CLI：
/// - 列定义与「失败清单」sheet 是同一条数据契约，放在一起不容易漂移；
/// - CSV → xlsx 的整条链路都不需要 CLI 认识 EPPlus。
///
/// 支持三种输入：
/// 1. 失败清单 CSV：index,hex,shortCode,cells,stage,reason,expected,actual；
/// 2. CLI `export --format csv` 的图形清单：index,hex,shortCode,nonEmptyLayers,...；
/// 3. 只含 hex 或 shortCode 的简化 CSV（其余列按默认值补）。
///
/// 解析规则：
/// - hex 优先；没有 hex 或解析失败时才用 shortCode（颜色会被忽略，因为 ulong 不存颜色）；
/// - cells 缺失时按 ulong 现算；
/// - index 缺失时按行号（从 1 开始）编号。
/// </summary>
public static class FailureListCsv
{
    /// <summary>
    /// 失败清单的列头（与「失败清单」sheet 一致）。
    /// </summary>
    public const string Header =
        "index,hex,shortCode,cells,stage,reason,expected,actual";

    /// <summary>
    /// 读失败清单 CSV。
    ///
    /// config 用于 shortCode 解析与尺寸相关计算（CSV 本身不带尺寸）。
    /// </summary>
    public static IReadOnlyList<FailureRecord> Read(string path, ShapeConfig config)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(config);

        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"失败清单 CSV 不存在：{path}", path);
        }

        string[] lines = File.ReadAllLines(path, Encoding.UTF8);

        int headerIndex = -1;

        for (int i = 0; i < lines.Length; i++)
        {
            if (!string.IsNullOrWhiteSpace(lines[i]))
            {
                headerIndex = i;
                break;
            }
        }

        if (headerIndex < 0)
        {
            throw new InvalidDataException($"失败清单 CSV 是空文件：{path}");
        }

        List<string> headerFields = SplitLine(lines[headerIndex]);

        var columnIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < headerFields.Count; i++)
        {
            string name = headerFields[i].Trim();

            if (name.Length == 0)
                continue;

            columnIndex.TryAdd(name, i);
        }

        bool hasHex = columnIndex.ContainsKey("hex");
        bool hasShortCode = columnIndex.ContainsKey("shortCode");

        if (!hasHex && !hasShortCode)
        {
            throw new InvalidDataException(
                $"失败清单 CSV 缺少 hex / shortCode 列：{path}" +
                $"（表头：{lines[headerIndex]}）");
        }

        var records = new List<FailureRecord>();
        int ordinal = 0;

        for (int lineIndex = headerIndex + 1; lineIndex < lines.Length; lineIndex++)
        {
            string line = lines[lineIndex];

            if (string.IsNullOrWhiteSpace(line))
                continue;

            ordinal++;

            List<string> fields = SplitLine(line);

            string hexText = GetField(fields, columnIndex, "hex");
            string shortCodeText = GetField(fields, columnIndex, "shortCode");

            ulong value = 0;
            bool hasValue = false;

            if (!string.IsNullOrWhiteSpace(hexText))
            {
                hasValue = TryParseHex(hexText, out value);
            }

            if (!hasValue)
            {
                if (string.IsNullOrWhiteSpace(shortCodeText))
                {
                    throw new InvalidDataException(
                        $"失败清单 CSV 第 {lineIndex + 1} 行既没有可用的 hex，也没有 shortCode。");
                }

                try
                {
                    value = ShapeBridge.FromShortCode(shortCodeText.Trim(), config);
                }
                catch (Exception exception)
                    when (exception is ArgumentException or FormatException
                          or InvalidOperationException)
                {
                    throw new InvalidDataException(
                        $"失败清单 CSV 第 {lineIndex + 1} 行的 shortCode" +
                        $"「{shortCodeText}」无法解析：{exception.Message}",
                        exception);
                }
            }

            string shortCode = string.IsNullOrWhiteSpace(shortCodeText)
                ? ShapeBridge.ToShortCode(value, config)
                : shortCodeText.Trim();

            int index = ParseInt(GetField(fields, columnIndex, "index"), ordinal);

            int cells = ParseInt(
                GetField(fields, columnIndex, "cells"),
                FailureRecord.CountFilled(value, config));

            records.Add(new FailureRecord
            {
                Index = index,
                Value = value,
                ShortCode = shortCode,
                Cells = cells,
                Stage = GetField(fields, columnIndex, "stage"),
                Reason = GetField(fields, columnIndex, "reason"),
                Expected = GetField(fields, columnIndex, "expected"),
                Actual = GetField(fields, columnIndex, "actual"),
            });
        }

        return records;
    }

    /// <summary>
    /// 按列名取字段；列不存在或该行缺列时返回空串。
    /// </summary>
    private static string GetField(
        List<string> fields,
        Dictionary<string, int> columnIndex,
        string name)
    {
        if (!columnIndex.TryGetValue(name, out int index))
            return string.Empty;

        if (index >= fields.Count)
            return string.Empty;

        return fields[index].Trim();
    }

    private static bool TryParseHex(string text, out ulong value)
    {
        string trimmed = text.Trim();

        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[2..];

        trimmed = trimmed
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .Replace("_", string.Empty, StringComparison.Ordinal);

        return ulong.TryParse(
            trimmed,
            NumberStyles.HexNumber,
            CultureInfo.InvariantCulture,
            out value);
    }

    private static int ParseInt(string text, int fallback)
    {
        if (string.IsNullOrWhiteSpace(text))
            return fallback;

        return int.TryParse(
            text.Trim(),
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out int value)
            ? value
            : fallback;
    }

    /// <summary>
    /// 最小 RFC 4180 拆分：支持双引号包裹与 "" 转义。
    /// </summary>
    private static List<string> SplitLine(string line)
    {
        var fields = new List<string>();
        var buffer = new StringBuilder();
        bool quoted = false;

        for (int i = 0; i < line.Length; i++)
        {
            char current = line[i];

            if (quoted)
            {
                if (current == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"')
                    {
                        buffer.Append('"');
                        i++;
                    }
                    else
                    {
                        quoted = false;
                    }
                }
                else
                {
                    buffer.Append(current);
                }

                continue;
            }

            if (current == '"')
            {
                quoted = true;
            }
            else if (current == ',')
            {
                fields.Add(buffer.ToString());
                buffer.Clear();
            }
            else
            {
                buffer.Append(current);
            }
        }

        fields.Add(buffer.ToString());

        return fields;
    }
}
