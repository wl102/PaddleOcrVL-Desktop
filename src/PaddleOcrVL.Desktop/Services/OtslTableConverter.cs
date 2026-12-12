using System.Text;
using System.Text.RegularExpressions;

namespace PaddleOcrVL.Desktop.Services;

/// <summary>
/// Converts PaddleOCR-VL OTSL table tokens (&lt;fcel&gt;, &lt;ecel&gt;, &lt;lcel&gt;, &lt;ucel&gt;, &lt;xcel&gt;, &lt;nl&gt;)
/// into clean Markdown tables. Falls back to raw text if input is not OTSL.
/// </summary>
public static partial class OtslTableConverter
{
    [GeneratedRegex(@"<(fcel|ecel|lcel|ucel|xcel|nl)>", RegexOptions.Compiled)]
    private static partial Regex OtslTagRegex();

    public static string ConvertIfOtsl(string rawOutput)
    {
        if (string.IsNullOrWhiteSpace(rawOutput))
        {
            return rawOutput;
        }

        if (!rawOutput.Contains("<fcel>", StringComparison.Ordinal) &&
            !rawOutput.Contains("<ecel>", StringComparison.Ordinal) &&
            !rawOutput.Contains("<nl>", StringComparison.Ordinal))
        {
            return rawOutput.Trim();
        }

        var rows = new List<List<string>>();
        var currentRow = new List<string>();
        var matches = OtslTagRegex().Matches(rawOutput);

        for (int i = 0; i < matches.Count; i++)
        {
            var tag = matches[i].Groups[1].Value;
            int contentStart = matches[i].Index + matches[i].Length;
            int contentEnd = (i + 1 < matches.Count) ? matches[i + 1].Index : rawOutput.Length;
            string cellText = rawOutput[contentStart..contentEnd]
                .Replace("\r", " ")
                .Replace("\n", " ")
                .Replace("|", "\\|")
                .Trim();

            switch (tag)
            {
                case "nl":
                    if (currentRow.Count > 0)
                    {
                        rows.Add(currentRow);
                        currentRow = new List<string>();
                    }
                    break;
                case "fcel":
                    currentRow.Add(cellText);
                    break;
                case "ecel":
                    currentRow.Add(string.Empty);
                    break;
                case "lcel":
                case "ucel":
                case "xcel":
                    // Merged span continuation cell
                    currentRow.Add(string.Empty);
                    break;
            }
        }

        if (currentRow.Count > 0)
        {
            rows.Add(currentRow);
        }

        if (rows.Count == 0)
        {
            return rawOutput.Trim();
        }

        int colCount = rows.Max(r => r.Count);
        if (colCount == 0)
        {
            return rawOutput.Trim();
        }

        var sb = new StringBuilder();
        for (int r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            sb.Append('|');
            for (int c = 0; c < colCount; c++)
            {
                var val = c < row.Count ? row[c] : string.Empty;
                sb.Append(' ').Append(val).Append(" |");
            }
            sb.AppendLine();

            if (r == 0)
            {
                sb.Append('|');
                for (int c = 0; c < colCount; c++)
                {
                    sb.Append(" --- |");
                }
                sb.AppendLine();
            }
        }

        return sb.ToString().TrimEnd();
    }
}
