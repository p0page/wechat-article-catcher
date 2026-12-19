using System.Globalization;
using System.Text.RegularExpressions;

internal static partial class ArticleList
{
    internal sealed record Article(DateOnly Date, string Title, string Reads, string Likes);
    internal sealed record Entry(string Label, IReadOnlyList<string> Text)
    {
        public int? FoldCount { get; } = ParseFoldCount(Text.Count == 1 ? Text[0] : Label);
    }
    internal sealed record Fold(int Index, DateOnly Date, int Count);
    internal sealed record Result(List<Article> Articles, DateOnly? Oldest, Fold? PendingFold, string? StopMessage);

    public static Result Parse(IReadOnlyList<Entry> entries, DateOnly today, DateOnly cutoff)
    {
        var articles = new List<Article>();
        DateOnly? date = null;
        DateOnly? oldest = null;
        Fold? pending = null;

        for (var index = 0; index < entries.Count; index++)
        {
            var entry = entries[index];
            if (PageStatus().IsMatch(entry.Label))
                return new(articles, oldest, pending, $"微信显示「{entry.Label}」。");

            if (entry.FoldCount is int count)
            {
                if (date is not null)
                    pending ??= new(index, date.Value, count);
                continue;
            }

            if (entry.Label.Length > 0)
            {
                date = ParseDate(entry.Label, today);
                if (date is null)
                    continue;
                if (oldest is not null && date > oldest)
                    return new(articles, oldest, pending, "发布日期顺序发生变化，请检查微信中的文章列表。");

                oldest = date;
                if (date < cutoff)
                    break;
                continue;
            }

            // Save in list order. Later groups are processed once this fold has been expanded.
            if (pending is null && date is not null && ReadArticle(entry, date.Value) is { } article)
                articles.Add(article);
        }

        return new(articles, oldest, pending, null);
    }

    internal static int? ParseFoldCount(string label)
    {
        if (label.Length == 0)
            return null;
        var match = Folded().Match(label);
        return match.Success && int.TryParse(match.Groups[1].Value, out var count) && count > 0 ? count : null;
    }

    internal static bool Expanded(Fold fold, IReadOnlyList<Entry> before, IReadOnlyList<Entry> after)
    {
        // A newly loaded batch elsewhere in the list must not count as an expansion.
        if (fold.Index == 0 || after.Count - fold.Index < fold.Count)
            return false;
        var previous = before[fold.Index - 1];
        var anchor = after[fold.Index - 1];
        if (anchor.Label != previous.Label || anchor.Text.FirstOrDefault() != previous.Text.FirstOrDefault())
            return false;

        for (var offset = 0; offset < fold.Count; offset++)
        {
            if (ReadArticle(after[fold.Index + offset], fold.Date) is null)
                return false;
        }
        return true;
    }

    private static Article? ReadArticle(Entry entry, DateOnly date)
    {
        for (var i = 1; i < entry.Text.Count; i++)
        {
            var match = Statistics().Match(entry.Text[i].Normalize(System.Text.NormalizationForm.FormKC));
            if (match.Success)
                return new(date, entry.Text[0], match.Groups["reads"].Value, match.Groups["likes"].Value);
        }
        return null;
    }

    internal static IReadOnlyList<string> SplitCardLabel(string label)
    {
        var text = label.Trim();
        if (text.Length == 0)
            return [];

        // Keep any earlier occurrence of 阅读 in the title, and preserve the original title text.
        var start = text.LastIndexOf("阅读", StringComparison.Ordinal);
        if (start > 0 && char.IsWhiteSpace(text[start - 1]))
        {
            var statistics = text[start..];
            if (Statistics().IsMatch(statistics.Normalize(System.Text.NormalizationForm.FormKC)))
                return [text[..start].TrimEnd(), statistics];
        }

        return [text];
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

    [GeneratedRegex(@"^(?:余下|其余|剩余)\s*([0-9]+)\s*篇$")]
    private static partial Regex Folded();

    [GeneratedRegex(@"访问过于频繁|操作过于频繁|访问受限|请完成验证|安全验证|网络异常|加载失败")]
    private static partial Regex PageStatus();
}
