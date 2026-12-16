using System.Globalization;
using System.Text.RegularExpressions;

internal static partial class ArticleList
{
    internal sealed record Article(DateOnly Date, string Title, string Reads, string Likes);
    internal sealed record Entry(string Label, IReadOnlyList<string> Text);
    internal sealed record Result(List<Article> Articles, DateOnly? Oldest, bool HasFoldedArticles, string? StopMessage);

    public static Result Parse(IEnumerable<Entry> entries, DateOnly today, DateOnly cutoff)
    {
        var articles = new List<Article>();
        DateOnly? date = null;
        DateOnly? oldest = null;
        var folded = false;

        foreach (var entry in entries)
        {
            if (PageStatus().IsMatch(entry.Label))
                return new(articles, oldest, folded, $"微信显示「{entry.Label}」。");

            if (entry.Label.Length > 0)
            {
                date = ParseDate(entry.Label, today);
                if (date is null)
                    continue;
                if (oldest is not null && date > oldest)
                    return new(articles, oldest, folded, "发布日期顺序发生变化，请检查微信中的文章列表。");

                oldest = date;
                if (date < cutoff)
                    break;
                continue;
            }

            if (date is null)
                continue;

            if (entry.Text.Count == 1 && Folded().IsMatch(entry.Text[0]))
                folded = true;

            // The accessibility provider exposes each article title and its statistics in the same group.
            if (entry.Text.Count < 2)
                continue;
            var title = entry.Text[0];
            foreach (var line in entry.Text.Skip(1))
            {
                var match = Statistics().Match(line.Normalize(System.Text.NormalizationForm.FormKC));
                if (!match.Success)
                    continue;

                articles.Add(new(date.Value, title, match.Groups["reads"].Value, match.Groups["likes"].Value));
                break;
            }
        }

        return new(articles, oldest, folded, null);
    }

    internal static DateOnly? ParseDate(string text, DateOnly today)
    {
        switch (text)
        {
            case "今天": case "今日": return today;
            case "昨天": case "昨日": return today.AddDays(-1);
            case "前天": return today.AddDays(-2);
        }

        var weekday = Weekday().Match(text);
        if (weekday.Success)
        {
            var day = "日一二三四五六天".IndexOf(weekday.Groups[1].Value, StringComparison.Ordinal) % 7;
            var daysBack = ((int)today.DayOfWeek - day + 7) % 7;
            return today.AddDays(daysBack == 0 ? -7 : -daysBack);
        }

        if (DateOnly.TryParseExact(text, ["yyyy年M月d日", "yyyy-M-d", "yyyy/M/d", "yyyy.M.d"],
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var fullDate))
            return fullDate <= today ? fullDate : null;

        // The list omits the year on recent dates. Try this year before checking the previous year.
        string[] monthDayFormats = ["yyyy-M月d日", "yyyy-M-d", "yyyy-M/d", "yyyy-M.d"];
        foreach (var year in new[] { today.Year, today.Year - 1 })
        {
            if (DateOnly.TryParseExact($"{year}-{text}", monthDayFormats, CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var shortDate) && shortDate <= today)
                return shortDate;
        }

        return null;
    }

    [GeneratedRegex(@"^(?:星期|周|礼拜)([日天一二三四五六])$")]
    private static partial Regex Weekday();

    [GeneratedRegex(@"^阅读\s*(?<reads>[0-9][0-9,]*(?:\.[0-9]+)?(?:万|亿)?\+?)(?=\s|赞|$)(?:\s*赞\s*(?<likes>[0-9][0-9,]*(?:\.[0-9]+)?(?:万|亿)?\+?))?")]
    private static partial Regex Statistics();

    [GeneratedRegex(@"^(?:余下|其余|剩余)\s*\d+\s*篇$")]
    private static partial Regex Folded();

    [GeneratedRegex(@"访问过于频繁|操作过于频繁|访问受限|请完成验证|安全验证|网络异常|加载失败")]
    private static partial Regex PageStatus();
}
