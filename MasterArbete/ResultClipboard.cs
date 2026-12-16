using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;

namespace MasterArbete;

/// <summary>
/// Copies a result table to the clipboard in two forms at once: as HTML, which
/// Word, Google Docs and Outlook paste as a real table, and as tab-separated
/// text, which Excel pastes into columns.
/// </summary>
public static class ResultClipboard
{
    /// <summary>
    /// Copies <paramref name="lines"/> (shown above the table) and the table,
    /// whose first row is the header. Returns false if another program held
    /// the clipboard.
    /// </summary>
    public static bool Copy(IReadOnlyList<string> lines, IReadOnlyList<IReadOnlyList<string>> table)
    {
        var data = new DataObject();
        data.SetData(DataFormats.UnicodeText, ToText(lines, table));
        data.SetData(DataFormats.Html, ToClipboardHtml(lines, table));
        try
        {
            Clipboard.SetDataObject(data, copy: true);
            return true;
        }
        catch (COMException)
        {
            return false;
        }
    }

    // The lines, an empty line, then the table with tabs between the cells.
    public static string ToText(IReadOnlyList<string> lines, IReadOnlyList<IReadOnlyList<string>> table) =>
        string.Join("\r\n", lines.Append("").Concat(table.Select(row => string.Join("\t", row)))) + "\r\n";

    public static string ToHtml(IReadOnlyList<string> lines, IReadOnlyList<IReadOnlyList<string>> table)
    {
        var html = new StringBuilder();
        foreach (string line in lines)
            html.Append("<p>").Append(WebUtility.HtmlEncode(line)).Append("</p>");
        html.Append("<table border=\"1\" cellspacing=\"0\" cellpadding=\"4\" style=\"border-collapse:collapse\">");
        for (int r = 0; r < table.Count; r++)
        {
            string cell = r == 0 ? "th" : "td";
            html.Append("<tr>");
            foreach (string value in table[r])
                html.Append('<').Append(cell).Append('>').Append(WebUtility.HtmlEncode(value)).Append("</").Append(cell).Append('>');
            html.Append("</tr>");
        }
        html.Append("</table>");
        return html.ToString();
    }

    // The clipboard's HTML format: a header giving the byte offsets (in UTF-8)
    // of the document and of the fragment to paste.
    private static string ToClipboardHtml(IReadOnlyList<string> lines, IReadOnlyList<IReadOnlyList<string>> table)
    {
        const string header = "Version:0.9\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
        const string before = "<html><head><meta charset=\"utf-8\"></head><body><!--StartFragment-->";
        const string after = "<!--EndFragment--></body></html>";
        string fragment = ToHtml(lines, table);

        int headerLength = string.Format(header, 0, 0, 0, 0).Length;   // ASCII, so characters = bytes
        int startFragment = headerLength + Encoding.UTF8.GetByteCount(before);
        int endFragment = startFragment + Encoding.UTF8.GetByteCount(fragment);
        int endHtml = endFragment + Encoding.UTF8.GetByteCount(after);
        return string.Format(header, headerLength, endHtml, startFragment, endFragment) + before + fragment + after;
    }
}
