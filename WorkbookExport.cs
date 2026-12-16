using System.Globalization;
using System.IO;
using ClosedXML.Excel;

internal static class WorkbookExport
{
    public static void Save(string path, string account, IReadOnlyList<ArticleList.Article> articles)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("文章");
        string[] headers = ["公众号", "发布日期", "标题", "阅读量", "点赞数"];
        double[] widths = [20, 14, 84, 14, 14];
        for (var column = 1; column <= headers.Length; column++)
        {
            sheet.Cell(1, column).Value = headers[column - 1];
            sheet.Column(column).Width = widths[column - 1];
        }

        var header = sheet.Range(1, 1, 1, headers.Length);
        header.Style.Font.Bold = true;
        header.Style.Fill.BackgroundColor = XLColor.FromHtml("#EAF0F5");

        for (var index = 0; index < articles.Count; index++)
        {
            var article = articles[index];
            var row = sheet.Row(index + 2);
            row.Cell(1).Value = PreserveLeadingQuote(account);
            row.Cell(2).Value = article.Date.ToDateTime(TimeOnly.MinValue);
            row.Cell(2).Style.NumberFormat.Format = "yyyy-mm-dd";
            row.Cell(3).Value = PreserveLeadingQuote(article.Title);
            row.Cell(3).Style.Alignment.WrapText = true;
            WriteCount(row.Cell(4), article.Reads);
            WriteCount(row.Cell(5), article.Likes);
        }

        // Finish writing the archive before replacing the last readable workbook.
        var temporaryPath = path + ".tmp";
        try
        {
            using (var stream = File.Create(temporaryPath))
                workbook.SaveAs(stream);
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    private static string PreserveLeadingQuote(string text)
    {
        // ClosedXML consumes the first apostrophe as Excel's text prefix.
        return text.StartsWith('\'') ? "'" + text : text;
    }

    private static void WriteCount(IXLCell cell, string text)
    {
        var culture = CultureInfo.InvariantCulture;
        var format = text.Contains(',') ? "#,##0" : "0";
        if (long.TryParse(text, NumberStyles.AllowThousands, culture, out var count) &&
            count <= 999_999_999_999_999 && count.ToString(format, culture) == text)
        {
            cell.Value = count;
            cell.Style.NumberFormat.Format = format;
        }
        else if (text.Length > 0)
        {
            cell.Value = text;
        }
    }
}
