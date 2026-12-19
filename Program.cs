using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Automation;

internal static class Program
{
    private sealed record Expansion(ArticleList.Fold Fold, IReadOnlyList<ArticleList.Entry> Before, long Deadline);

    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        WeChatPage.UsePhysicalPixels();
        var today = DateOnly.FromDateTime(DateTime.Now);

        if (args.Length > 1)
        {
            Console.Error.WriteLine("用法：start.cmd [YYYY-MM-DD]");
            return 1;
        }

        if (args.Length == 0)
            Console.Write("请输入截止日期（YYYY-MM-DD，含当天）：");

        if (!DateOnly.TryParseExact((args.FirstOrDefault() ?? Console.ReadLine())?.Trim(), "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var cutoff) || cutoff > today)
        {
            Console.Error.WriteLine("请输入今天或更早的日期，格式为 YYYY-MM-DD。");
            return 1;
        }

        Console.WriteLine("请在 5 秒内切回微信公众号「文章」页。运行时按 Esc 或切出微信可停止。");
        if (!Wait(TimeSpan.FromSeconds(5)))
            return 0;

        try
        {
            var page = WeChatPage.OpenForeground();
            if (page is null)
            {
                Console.Error.WriteLine("前台未找到微信的公众号主页。请打开文章标签，待加载完成后重试。");
                return 1;
            }

            return Collect(page, today, cutoff);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Console.Error.WriteLine($"无法开始采集。{error.Message}");
            return 1;
        }
    }

    private static int Collect(WeChatPage page, DateOnly today, DateOnly cutoff)
    {
        var account = page.Account;
        var directory = Path.GetFullPath("output");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"articles-{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Environment.ProcessId}.xlsx");
        var articles = new List<ArticleList.Article>();
        WorkbookExport.Save(path, account, articles);

        Console.WriteLine($"正在采集「{account}」，保留 {cutoff:yyyy-MM-dd} 及更新的文章。");
        Console.WriteLine($"保存到 {path}");

        var seen = new HashSet<(DateOnly Date, string Title)>();
        var savedCount = 0;
        Expansion? expanding = null;
        int? previousPosition = null;
        var unchanged = 0;
        var reason = "手动停止。";
        var reachedCutoff = false;
        try
        {
            while (!WeChatPage.EscapePressed)
            {
                var snapshot = page.Read();
                var position = snapshot.Position;
                var result = ArticleList.Parse(snapshot.Entries, today, cutoff);
                if (expanding is not null && !ArticleList.Expanded(expanding.Fold, expanding.Before, snapshot.Entries))
                {
                    if (result.StopMessage is not null)
                    {
                        reason = result.StopMessage;
                        break;
                    }
                    if (Environment.TickCount64 >= expanding.Deadline)
                    {
                        reason = $"未能确认 {expanding.Fold.Date:yyyy-MM-dd} 的「余下 {expanding.Fold.Count} 篇」已全部加载，采集已停止。";
                        break;
                    }
                    if (!Wait(TimeSpan.FromMilliseconds(350)))
                        break;
                    continue;
                }
                expanding = null;
                foreach (var article in result.Articles)
                {
                    if (seen.Add((article.Date, article.Title)))
                        articles.Add(article);
                }

                if (articles.Count != savedCount)
                {
                    WorkbookExport.Save(path, account, articles);
                    savedCount = articles.Count;
                    Console.WriteLine($"已保存 {savedCount} 篇，已读到 {articles[^1].Date:yyyy-MM-dd}。");
                }
                if (result.StopMessage is not null)
                {
                    reason = result.StopMessage;
                    break;
                }

                if (result.PendingFold is { } fold)
                {
                    if (WeChatPage.EscapePressed)
                        break;
                    Console.WriteLine($"正在展开 {fold.Date:yyyy-MM-dd} 的「余下 {fold.Count} 篇」…");
                    page.Expand(snapshot, fold);
                    expanding = new(fold, snapshot.Entries, Environment.TickCount64 + 6000);
                    previousPosition = null;
                    if (!Wait(TimeSpan.FromMilliseconds(700)))
                        break;
                    continue;
                }

                if (result.Oldest < cutoff)
                {
                    reason = $"读到 {result.Oldest:yyyy-MM-dd}，早于截止日 {cutoff:yyyy-MM-dd}，采集结束。";
                    reachedCutoff = true;
                    break;
                }

                unchanged = position == previousPosition ? unchanged + 1 : 0;
                previousPosition = position;
                if (unchanged >= 4)
                {
                    if (!Wait(TimeSpan.FromSeconds(6)))
                        break;
                    if (page.Read().Position != position)
                    {
                        unchanged = 0;
                        continue;
                    }

                    reason = "列表一直停在同一位置，未确认到达截止日。";
                    break;
                }

                if (WeChatPage.EscapePressed)
                    break;
                page.ScrollDown();
                if (!Wait(TimeSpan.FromMilliseconds(1400)))
                    break;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ElementNotAvailableException)
        {
            reason = error is ElementNotAvailableException ? "微信页面已关闭或切换。" : error.Message;
        }

        Console.WriteLine($"{reason} 已保存 {savedCount} 篇。");
        return reachedCutoff ? 0 : 2;
    }

    private static bool Wait(TimeSpan duration)
    {
        var until = Environment.TickCount64 + (long)duration.TotalMilliseconds;
        do
        {
            if (WeChatPage.EscapePressed)
                return false;
            Thread.Sleep(50);
        } while (Environment.TickCount64 < until);

        return true;
    }
}
