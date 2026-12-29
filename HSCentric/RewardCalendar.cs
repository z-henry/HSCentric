using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using HSCentric.Probe;
using Newtonsoft.Json;

namespace HSCentric
{
    // The network worker only publishes schedules. It owns no accounts or process handles.
    internal sealed class RewardCalendar : IDisposable
    {
        internal sealed class Snapshot
        {
            public DateTime UpdatedUtc { get; set; }
            public DateTime SeasonUtc { get; set; }
            public EventTrack[] Tracks { get; set; } = Array.Empty<EventTrack>();
            public EventTrack[] History { get; set; } = Array.Empty<EventTrack>();
            public Dictionary<string, string> Sources { get; set; } = new Dictionary<string, string>();
            public bool WikiAvailable { get; set; }
            public string Error { get; set; }
            internal bool Cached { get; set; }
            internal bool Fresh(DateTime now) => !Cached && Error == null && UpdatedUtc <= now &&
                now - UpdatedUtc < TimeSpan.FromHours(7);
        }

        internal sealed class Article
        {
            internal string Id, Title;
            internal DateTime Day;
        }

        private const string News = "https://hs.blizzard.cn/news/";
        private const string Wiki = "https://hearthstone.wiki.gg/wiki/Event_Track";
        private const string Cache = "reward-calendar.json";
        private readonly CancellationTokenSource cancel = new CancellationTokenSource();
        private readonly object gate = new object();
        private readonly Func<CancellationToken, Task<Snapshot>> fetch;
        private volatile Snapshot current = ReadCache();
        private DateTime due;
        private Task worker;
        internal Snapshot Current => current;

        internal RewardCalendar(Func<CancellationToken, Task<Snapshot>> fetch = null)
        {
            this.fetch = fetch ?? Fetch;
        }

        private static Snapshot ReadCache()
        {
            try
            {
                if (File.Exists(Cache))
                {
                    var data = JsonConvert.DeserializeObject<Snapshot>(File.ReadAllText(Cache));
                    if (data != null && data.UpdatedUtc.Kind == DateTimeKind.Utc)
                    {
                        data.Tracks = (data.Tracks ?? Array.Empty<EventTrack>()).Where(t => t?.ValidWindow() == true).ToArray();
                        data.History = (data.History ?? Array.Empty<EventTrack>()).Where(t => t?.ValidWindow() == true).ToArray();
                        data.Cached = true;
                        return data;
                    }
                }
            }
            catch (Exception) { /* A bad cache must not block startup or the first refresh. */ }
            return new Snapshot();
        }

        internal Snapshot ReadStatus(out bool refreshing, out DateTime next)
        {
            lock (gate)
            {
                refreshing = worker != null && !worker.IsCompleted;
                next = due;
                return current;
            }
        }

        // Manual and periodic requests share a single worker and never wait on HTTP under the account lock.
        internal void RefreshIfDue(DateTime now, bool force = false)
        {
            lock (gate)
            {
                if (cancel.IsCancellationRequested || (!force && now < due) || (worker != null && !worker.IsCompleted)) return;
                due = now.AddHours(6);
                worker = Task.Run(Update);
            }
        }

        private async Task Update()
        {
            try
            {
                var schedule = await fetch(cancel.Token).ConfigureAwait(false);
                cancel.Token.ThrowIfCancellationRequested();
                File.WriteAllText(Cache + ".tmp", JsonConvert.SerializeObject(schedule, Formatting.Indented));
                if (File.Exists(Cache)) File.Replace(Cache + ".tmp", Cache, null);
                else File.Move(Cache + ".tmp", Cache);
                current = schedule;
                Out.Info($"[活动日历] 国服公告已更新，识别到 {schedule.Tracks.Length} 条活动路线。" +
                    (schedule.WikiAvailable ? "" : "Wiki 暂不可用，仅采用国服明确的活动信息。"));
            }
            catch (Exception ex) when (!cancel.IsCancellationRequested)
            {
                // Keep the previous data visible, but never authorize a wake after a failed update.
                var previous = current;
                current = new Snapshot { Error = "国服日历更新失败，已暂停按公告唤醒", UpdatedUtc = previous.UpdatedUtc,
                    Cached = true, Tracks = previous.Tracks, History = previous.History, Sources = previous.Sources,
                    WikiAvailable = previous.WikiAvailable };
                Out.Error("[活动日历] " + current.Error + "。" + ex.GetType().Name);
            }
            catch (Exception) when (cancel.IsCancellationRequested) { }
        }

        public void Dispose()
        {
            lock (gate) cancel.Cancel();
            if (worker == null || worker.Wait(3000)) cancel.Dispose();
        }

        internal static async Task<Snapshot> Fetch(CancellationToken stop)
        {
            using (var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate }) {
                MaxResponseContentBufferSize = 2 * 1024 * 1024, Timeout = TimeSpan.FromSeconds(12) })
            {
                client.DefaultRequestHeaders.UserAgent.ParseAdd("HSCentric-Calendar/1.0");
                var now = DateTime.UtcNow;
                var articles = Index(await Download(client, News, stop).ConfigureAwait(false), now);
                var pages = new Dictionary<string, string>();
                foreach (var article in articles.Where(a => IsPatch(a.Title)).Take(6))
                {
                    var body = await Download(client, News + article.Id + "/index.html", stop).ConfigureAwait(false);
                    if (!body.Contains("publish-date") || !body.Contains("炉石传说"))
                        throw new InvalidDataException("公告正文不可用");
                    pages.Add(article.Id, body);
                }
                string wiki = "";
                try { wiki = await Download(client, Wiki, stop).ConfigureAwait(false); }
                catch (HttpRequestException) { }
                catch (TaskCanceledException) when (!stop.IsCancellationRequested) { }
                return Parse(articles, pages, wiki, now);
            }
        }

        private static async Task<string> Download(HttpClient client, string url, CancellationToken stop)
        {
            using (var response = await client.GetAsync(url, stop).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                return Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false));
            }
        }

        private static Regex Pattern(string value) => new Regex(value, RegexOptions.Singleline |
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        private static readonly Regex ArticleLink = Pattern(
            @"<a\b[^>]*href=[""'](?:https://hs\.blizzard\.cn)?/news/(\d{5,10})/(?:index\.html)?[""'][^>]*class=[""']article-item[""'][^>]*>(.*?)</a>");
        private static readonly Regex Title = Pattern(@"class=[""']title[""']>(.*?)</div>");
        private static readonly Regex When = Pattern(@"data-time=[""'](\d{4}-\d\d-\d\d)[""']");
        private static readonly Regex Tags = Pattern(@"<[^>]+>");
        private static readonly Regex Head = Pattern(@"<h[2345]\b[^>]*>(.*?)</h[2345]>");
        private static readonly Regex Range = Pattern(
            @"(?:(20\d\d)年)?(\d{1,2})月(\d{1,2})日?\s*(?:至|到|[-~—–～])\s*(?:(20\d\d)年)?(?:(\d{1,2})月)?(\d{1,2})日");
        private static readonly Regex Art = Pattern(@"_Event_([a-z0-9]+)_\d+x\d+");
        private static readonly Regex Evidence = Pattern(@"活动(?:任务|经验|奖励路线|通行证)|特殊奖励路线|特别.{0,12}奖励路线");
        private static readonly Regex Ignore = Pattern(@"赛季通行证|酒馆战棋奖励|商店|乱斗|登录奖励|暗月宝藏|电竞|挑战赛|掉宝|网页|联动|线下|直播|商城");
        private static string Plain(string html) => WebUtility.HtmlDecode(Tags.Replace(html, "")).Trim();
        private static bool IsPatch(string title) => title.Contains("补丁") || title.Contains("游戏内活动") ||
            title.Contains("活动奖励路线") || title.Contains("扩展包现已上线");

        internal static Article[] Index(string html, DateTime utc)
        {
            var result = new List<Article>();
            var today = utc.AddHours(8).Date;
            foreach (Match link in ArticleLink.Matches(html))
            {
                var body = link.Groups[2].Value;
                string id = link.Groups[1].Value, title = Plain(Title.Match(body).Groups[1].Value);
                if (title.Length == 0 || result.Any(a => a.Id == id) ||
                    !DateTime.TryParseExact(When.Match(body).Groups[1].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out DateTime day) || day > today || day < today.AddDays(-100)) continue;
                result.Add(new Article { Id = id, Title = title, Day = day });
            }
            if (!result.Any(a => IsPatch(a.Title))) throw new InvalidDataException("无法识别近期公告");
            return result.OrderByDescending(a => a.Day).ToArray();
        }

        // CN news usually gives dates only. Use noon Beijing time (never midnight) and
        // stop using the announcement at the beginning of its last day. Actual game times take priority.
        private static DateTime NoonUtc(DateTime day) => DateTime.SpecifyKind(day.Date.AddHours(4), DateTimeKind.Utc);
        private static bool Dates(Match m, DateTime published, out DateTime start, out DateTime end)
        {
            start = end = default(DateTime);
            if (!m.Success) return false;
            int Part(int i, int fallback) => m.Groups[i].Success ? int.Parse(m.Groups[i].Value, CultureInfo.InvariantCulture) : fallback;
            try
            {
                int month = Part(2, 0), until = Part(5, month);
                int year = Part(1, published.Year + (month < published.Month - 6 ? 1 : 0));
                var first = new DateTime(year, month, Part(3, 0));
                var last = new DateTime(Part(4, year + (until < month ? 1 : 0)), until, Part(6, 0));
                if (first < published.AddDays(-30) || first > published.AddDays(90) ||
                    first >= last || last > first.AddDays(90)) return false;
                start = NoonUtc(first);
                end = NoonUtc(last).AddHours(-12);
                return true;
            }
            catch (ArgumentOutOfRangeException) { return false; }
        }

        internal static Snapshot Parse(Article[] articles, IDictionary<string, string> pages, string wiki, DateTime now)
        {
            var result = new Snapshot { UpdatedUtc = now };
            var tracks = new List<EventTrack>();
            var history = new List<EventTrack>();
            // Only let the community list corroborate artwork on a dated official event.
            var names = Pattern(@"href=[""']/wiki/Event_Track/([^""'#?]+)[""']").Matches(wiki)
                .Cast<Match>().Take(150).Select(m => Regex.Replace(m.Groups[1].Value, "[^a-zA-Z0-9]", "")).ToArray();
            result.WikiAvailable = names.Length > 0;
            foreach (var article in articles)
            {
                const string release = "扩展包现已上线";
                int split = article.Title.IndexOf(release, StringComparison.Ordinal);
                if (split > 0 && !article.Title.Contains("酒馆战棋") &&
                    articles.Any(a => a.Title == article.Title.Substring(0, split) + "奖励路线更新" &&
                        a.Day <= article.Day && a.Day >= article.Day.AddDays(-30)))
                    result.SeasonUtc = new[] { result.SeasonUtc, NoonUtc(article.Day) }.Max();

                if (!pages.TryGetValue(article.Id, out string html)) continue;
                var headings = Head.Matches(html);
                for (int i = 0; i < headings.Count; i++)
                {
                    var heading = headings[i];
                    string title = Plain(heading.Groups[1].Value);
                    if (title.Length == 0 || title.Length > 100 || Ignore.IsMatch(title)) continue;
                    int from = heading.Index + heading.Length;
                    int to = i + 1 < headings.Count ? headings[i + 1].Index : html.Length;
                    string section = html.Substring(from, Math.Min(to - from, 5000));
                    string text = Plain(section);
                    string art = Art.Match(section).Groups[1].Value;
                    bool verifiedByWiki = art.Length >= 6 && names.Any(n => n.StartsWith(art, StringComparison.OrdinalIgnoreCase));
                    if (art.Length == 0 && !title.Contains("游戏内活动") &&
                        !(title.Contains("活动") && (text.Contains("活动经验") || text.Contains("活动奖励路线")))) continue;
                    if (!Dates(Range.Match(title + " " + text), article.Day, out var start, out var end)) continue;
                    bool ended = end <= now;
                    // Past events with official event art and rewards are display-only. Never relax wake evidence.
                    if (!Evidence.IsMatch(text) && !verifiedByWiki &&
                        !(ended && art.Length > 0 && title.EndsWith("活动", StringComparison.Ordinal) && text.Contains("奖励"))) continue;
                    var destination = ended ? history : tracks;
                    if (destination.Any(t => t.StartUtc == start)) continue;
                    result.Sources[article.Id] = article.Title;
                    destination.Add(new EventTrack { State = ended ? "Ended" : "Upcoming", Name = title, StartUtc = start,
                        EndUtc = end, NewsId = article.Id });
                }
            }
            result.Tracks = tracks.OrderBy(t => t.StartUtc).ToArray();
            result.History = history.OrderBy(t => t.StartUtc).ToArray();
            return result;
        }
    }
}
