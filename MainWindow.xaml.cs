using System.Xml.Linq;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Threading;
using Application = System.Windows.Application;

namespace RJohnModStats;

public class ModCardItem
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string DeltaText { get; set; } = "";
    public string Col1Label { get; set; } = "";
    public string Col1Value { get; set; } = "—";
    public string Col2Label { get; set; } = "";
    public string Col2Value { get; set; } = "—";
    public string Col3Label { get; set; } = "";
    public string Col3Value { get; set; } = "—";
    public string FooterText { get; set; } = "";
    public string TargetUrl { get; set; } = "";
}

public partial class MainWindow : Window
{
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool FlashWindow(IntPtr hwnd, bool bInvert);
    private static readonly string GhApi = "https://" + string.Join(".", "api", "github", "com");
    private static readonly string NxApi = "https://" + string.Join(".", "api", "nexusmods", "com");
    private static readonly string NxWeb = "https://" + string.Join(".", "www", "nexusmods", "com");
    private const string GhUser = "rj270387-maker";
        private static readonly string[] TrackedNexusGames = { "planetcrafter", "spaceengineers", "spaceengineers2", "subnautica", "satisfactory", "valheim", "enshrouded" };

    private readonly HttpClient _http = new();
    private readonly DispatcherTimer _timer = new();
    private readonly NotifyIcon _trayIcon;
    private readonly string _configPath = Path.Combine(AppContext.BaseDirectory, "config.json");
    private readonly Dictionary<string, int> _lastCounts = new();
    private readonly Dictionary<int, string> _lastPrStates = new();

    public ObservableCollection<ModCardItem> Cards { get; } = new();
    public ObservableCollection<KworkOrderItem> KworkOrders { get; } = new();
    private readonly KworkService _kworkService = new();
    private readonly DispatcherTimer _kworkTimer = new();
    private KworkFeedData _kworkData = new(); private int _lastUnreadMsgs = 0, _lastActiveOrders = 0;

    private string _nexusApiKey = "";
    private bool _isExit;

    public MainWindow()
    {
        InitializeComponent();
        ModsList.ItemsSource = Cards;
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("RJohnModStats/2.5");
        LoadConfig();
        LoadCachedCards();
        _trayIcon = new NotifyIcon
        {
            Icon = File.Exists(Path.Combine(AppContext.BaseDirectory, "app.ico"))
                ? new Icon(Path.Combine(AppContext.BaseDirectory, "app.ico"))
                : SystemIcons.Application,
            Text = "RJohnModStats",
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => ShowMainWindow();
        var menu = new ContextMenuStrip();
        menu.Items.Add("Открыть окно", null, (_, _) => ShowMainWindow());
        menu.Items.Add("Обновить сейчас", null, async (_, _) => await RefreshAllAsync());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Выход", null, (_, _) => ExitApp());
        _trayIcon.ContextMenuStrip = menu;
        _timer.Interval = TimeSpan.FromMinutes(10);
        _timer.Tick += async (_, _) => await RefreshAllAsync();
        _timer.Start();
        InitKworkMonitor();
        Loaded += async (_, _) =>
        {
            await RefreshAllAsync();
            await RefreshKworkAsync();
        };

    }

    private void ShowMainWindow() { Show(); WindowState = WindowState.Normal; Activate(); }
    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e) { if (!_isExit) { e.Cancel = true; Hide(); } }
    private void ExitApp() { _isExit = true; _trayIcon.Visible = false; _trayIcon.Dispose(); Application.Current.Shutdown(); }

    private void LoadConfig()
    {
        if (!File.Exists(_configPath)) return;
        try
        {
            var doc = JsonDocument.Parse(File.ReadAllText(_configPath));
            if (doc.RootElement.TryGetProperty("GitHubToken", out var gt) && !string.IsNullOrWhiteSpace(gt.GetString())) _http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", gt.GetString());
            if (doc.RootElement.TryGetProperty("NexusApiKey", out var k))
            {
                _nexusApiKey = k.GetString() ?? "";
                PwdNexusKey.Password = _nexusApiKey;
                if (!string.IsNullOrWhiteSpace(_nexusApiKey)) KeyPanel.Visibility = Visibility.Collapsed;
            }
        }
        catch { }
    }

    private void BtnToggleKey_Click(object sender, RoutedEventArgs e) =>
        KeyPanel.Visibility = KeyPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

    private void BtnSaveKey_Click(object sender, RoutedEventArgs e)
    {
        _nexusApiKey = PwdNexusKey.Password.Trim();
        File.WriteAllText(_configPath, JsonSerializer.Serialize(new { NexusApiKey = _nexusApiKey, GitHubToken = _http.DefaultRequestHeaders.Authorization?.Parameter ?? "" }));
        if (!string.IsNullOrWhiteSpace(_nexusApiKey)) KeyPanel.Visibility = Visibility.Collapsed;
        _ = RefreshAllAsync();
    }

    private async void BtnRefresh_Click(object sender, RoutedEventArgs e) => await RefreshAllAsync();

    private void Card_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is ModCardItem item && !string.IsNullOrWhiteSpace(item.TargetUrl))
            Process.Start(new ProcessStartInfo { FileName = item.TargetUrl, UseShellExecute = true });
    }
    private async Task RefreshAllAsync()
    {
        BtnRefresh.IsEnabled = false;
        TxtLastUpdate.Text = "Проверка статистики и отзывов...";
        try
        {
            var newCards = new List<ModCardItem>();
            List<NexusModInfo> nexusMods;
            try
            {
                nexusMods = await FetchAllMyNexusModsAsync();
            }
            catch
            {
                nexusMods = new List<NexusModInfo>();
                var cachePath = System.IO.Path.Combine(AppContext.BaseDirectory, "cards_cache.json");
                if (System.IO.File.Exists(cachePath))
                {
                    try
                    {
                        var cached = System.Text.Json.JsonSerializer.Deserialize<List<ModCardItem>>(System.IO.File.ReadAllText(cachePath));
                        if (cached != null)
                            newCards.AddRange(cached.Where(c => c.FooterText != null && c.FooterText.StartsWith("Nexus")));
                    }
                    catch { }
                }
            }
            foreach (var nx in nexusMods)
                {
                    string cleanName = System.Net.WebUtility.HtmlDecode(nx.Name);
                    string delta = TrackDelta($"nx_{nx.Game}_{nx.ModId}", nx.UniqueDownloads, cleanName, "нов. скач.");
                    string likeDelta = TrackDelta($"nx_like_{nx.Game}_{nx.ModId}", nx.Endorsements, cleanName, "нов. лайк!");
                    if (!string.IsNullOrEmpty(likeDelta))
                        delta = string.IsNullOrEmpty(delta) ? likeDelta : $"{delta} · {likeDelta}";

                    newCards.Add(new ModCardItem
                    {
                        Id = $"nx_{nx.Game}_{nx.ModId}",
                        Title = cleanName,
                        DeltaText = delta,
                        Col1Label = "Уник. (Nexus)",
                        Col1Value = nx.UniqueDownloads.ToString(),
                        Col2Label = "Всего (Nexus)",
                        Col2Value = nx.TotalDownloads.ToString(),
                        Col3Label = "Лайки (Nexus)",
                        Col3Value = nx.Endorsements.ToString(),
                        FooterText = $"Nexus ({nx.Game}) #{nx.ModId}",
                        TargetUrl = $"{NxWeb}/{nx.Game}/mods/{nx.ModId}?tab=posts"
                    });
                }

            string ghError = "";
            int pcDl = 0, se2Dl = 0, totalStars = 0, totalIssues = 0;
            var se2Tags = new List<string>();
            using var reposResp = await _http.GetAsync($"{GhApi}/users/{GhUser}/repos?per_page=100&sort=updated");
            if (reposResp.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await reposResp.Content.ReadAsStringAsync());
                foreach (var repo in doc.RootElement.EnumerateArray())
                {
                    if (repo.TryGetProperty("fork", out var f) && f.GetBoolean()) continue;
                    string repoName = repo.GetProperty("name").GetString() ?? "";
                    totalStars += repo.TryGetProperty("stargazers_count", out var st) ? st.GetInt32() : 0;
                    totalIssues += repo.TryGetProperty("open_issues_count", out var oi) ? oi.GetInt32() : 0;
                    var relInfo = await GetGitHubReleaseDownloadsAsync(GhUser, repoName);
                    TrackDelta($"gh_{repoName}", relInfo.Total, $"{repoName} (GitHub)", "нов. скач.");
                    if (repoName.Contains("PlanetCrafter", StringComparison.OrdinalIgnoreCase) || repoName.Contains("BatchBuildPlanner", StringComparison.OrdinalIgnoreCase) || repoName.Contains("InterplanetaryInventoryViewer", StringComparison.OrdinalIgnoreCase))
                        pcDl += relInfo.Total;
                    else if (repoName.Contains("SE2", StringComparison.OrdinalIgnoreCase) || repoName.Contains("AutoPullWelder", StringComparison.OrdinalIgnoreCase) || repoName.Contains("SmartCargoOrganizer", StringComparison.OrdinalIgnoreCase))
                    {
                        se2Dl += relInfo.Total;
                        if (relInfo.Tags.Count > 0) se2Tags.AddRange(relInfo.Tags);
                    }
                }
                TrackDelta("gh_issues_total", totalIssues, "GitHub Issues", "нов. обращение!");
            }
            else ghError = $"GitHub API: {(int)reposResp.StatusCode}";

            string prSummary = await GetAllPulsarPrStatusesAsync();
            newCards.Add(new ModCardItem
            {
                Id = "gh_all",
                Title = "GitHub • Репозитории и Pulsar PR",
                Col1Label = "Planet Crafter",
                Col1Value = string.IsNullOrEmpty(ghError) ? $"{pcDl} скач." : "—",
                Col2Label = "Space Eng. 2",
                Col2Value = string.IsNullOrEmpty(ghError) ? $"{se2Dl} скач." : "—",
                Col3Label = "Pulsar PR",
                Col3Value = prSummary,
                FooterText = string.IsNullOrEmpty(ghError) ? $"SE2: {(se2Tags.Count > 0 ? string.Join(" · ", se2Tags) : "-")}  |  Issues: {totalIssues}  •  ★ {totalStars}" : ghError,
                TargetUrl = "https://github.com"
            });

            newCards.AddRange(await FetchSteamGuidesBatchAsync(new[] { "3847134107", "3847794683", "3848585310", "3848589690", "3848592572" }));

            newCards.Add(await FetchYouTubeChannelCardAsync());
            Cards.Clear();
            foreach (var c in newCards) Cards.Add(c);
            SaveCachedCards(newCards);
            TxtLastUpdate.Text = $"Проектов: {Cards.Count} • Обновлено: {DateTime.Now:HH:mm:ss}";
        }
        catch (Exception ex) { TxtLastUpdate.Text = $"Ошибка: {ex.Message}"; }
        finally { BtnRefresh.IsEnabled = true; }
    }

    private string TrackDelta(string key, int current, string title, string unit)
    {
        if (_lastCounts.TryGetValue(key, out int prev) && current > prev)
        {
            int diff = current - prev;
            _lastCounts[key] = current;
            PlayKworkAlertSound();
            _trayIcon.ShowBalloonTip(5000, title, $"+{diff} {unit} (всего: {current})", ToolTipIcon.Info);
            return $"+{diff}";
        }
        _lastCounts[key] = current;
        return "";
    }
    private record NexusModInfo(string Game, int ModId, string Name, int UniqueDownloads, int TotalDownloads, int Endorsements, int Views);

    private async Task<(int Comments, int Bugs)> FetchNexusFeedbackAsync(string game, int modId)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{NxWeb}/{game}/mods/{modId}");
            req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) RJohnModStats/2.5");
            using var resp = await _http.SendAsync(req);
            if (!resp.IsSuccessStatusCode) return (0, 0);
            string html = await resp.Content.ReadAsStringAsync();
            int comments = 0, bugs = 0;
            var mPosts = Regex.Match(html, @"tab=posts[^>]*>[\s\S]*?<span[^>]*class=""alert""[^>]*>\s*(\d+)\s*<", RegexOptions.IgnoreCase);
            if (mPosts.Success) int.TryParse(mPosts.Groups[1].Value, out comments);
            var mBugs = Regex.Match(html, @"tab=bugs[^>]*>[\s\S]*?<span[^>]*class=""alert""[^>]*>\s*(\d+)\s*<", RegexOptions.IgnoreCase);
            if (mBugs.Success) int.TryParse(mBugs.Groups[1].Value, out bugs);
            return (comments, bugs);
        }
        catch { return (0, 0); }
    }

    private async Task<List<NexusModInfo>> FetchAllMyNexusModsAsync()
    {
        var list = new List<NexusModInfo>();
        if (string.IsNullOrWhiteSpace(_nexusApiKey)) return list;
        int myUserId = 0;
        using (var valReq = new HttpRequestMessage(HttpMethod.Get, $"{NxApi}/v1/users/validate.json"))
        {
            valReq.Headers.Add("apikey", _nexusApiKey);
            using var valResp = await _http.SendAsync(valReq);
            if (valResp.StatusCode == System.Net.HttpStatusCode.Unauthorized)
            {
                Dispatcher.Invoke(() => KeyPanel.Visibility = Visibility.Visible);
                return list;
            }
            if (!valResp.IsSuccessStatusCode)
                throw new System.Net.Http.HttpRequestException($"Nexus HTTP {(int)valResp.StatusCode}");
            using var doc = JsonDocument.Parse(await valResp.Content.ReadAsStringAsync());
            if (doc.RootElement.TryGetProperty("user_id", out var uid)) myUserId = uid.GetInt32();
        }
        var knownMods = new (string Game, int ModId)[]
            {
                ("planetcrafter", 290),
                ("planetcrafter", 288),
                ("planetcrafter", 287),
                ("planetcrafter", 282),
                ("spaceengineers2", 5),
                ("spaceengineers2", 4)
            };

            var loadedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddModFromJson(string game, JsonElement m)
            {
                int modId = m.GetProperty("mod_id").GetInt32();
                string key = $"{game}_{modId}";
                if (!loadedIds.Add(key)) return;

                string name = m.TryGetProperty("name", out var n) ? (n.GetString() ?? $"Mod #{modId}") : $"Mod #{modId}";
                int uniq = m.TryGetProperty("mod_unique_downloads", out var ud) ? ud.GetInt32() : 0;
                int tot = m.TryGetProperty("mod_downloads", out var td) ? td.GetInt32() : 0;
                int end = m.TryGetProperty("endorsement_count", out var ec) ? ec.GetInt32() : 0;
                list.Add(new NexusModInfo(game, modId, name, uniq, tot, end, 0));
            }

            // 1. Прямой запрос всех известных модов (никогда не выпадут при выходе новинок)
            foreach (var item in knownMods)
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, $"{NxApi}/v1/games/{item.Game}/mods/{item.ModId}.json");
                req.Headers.Add("apikey", _nexusApiKey);
                req.Headers.TryAddWithoutValidation("Application-Name", "RJohnModStats");
                req.Headers.TryAddWithoutValidation("Application-Version", "2.5.0");
                using var resp = await _http.SendAsync(req);
                if (!resp.IsSuccessStatusCode) continue;
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                AddModFromJson(item.Game, doc.RootElement);
            }

            // 2. Автоматический поиск новых модов автора из ленты последних добавленных
            foreach (var game in TrackedNexusGames)
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, $"{NxApi}/v1/games/{game}/mods/latest_added.json");
                req.Headers.Add("apikey", _nexusApiKey);
                req.Headers.TryAddWithoutValidation("Application-Name", "RJohnModStats");
                req.Headers.TryAddWithoutValidation("Application-Version", "2.5.0");
                using var resp = await _http.SendAsync(req);
                if (!resp.IsSuccessStatusCode) continue;
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                foreach (var m in doc.RootElement.EnumerateArray())
                {
                    int authorId = m.TryGetProperty("user", out var u) && u.TryGetProperty("member_id", out var mid) ? mid.GetInt32() : 0;
                    if (authorId != myUserId) continue;
                    AddModFromJson(game, m);
                }
            }

            return list;
        }

    private async Task<(int Total, List<string> Tags)> GetGitHubReleaseDownloadsAsync(string owner, string repo)
    {
        var tags = new List<string>();
        using var resp = await _http.GetAsync($"{GhApi}/repos/{owner}/{repo}/releases");
        if (!resp.IsSuccessStatusCode) return (0, tags);
        int sum = 0;
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        foreach (var r in doc.RootElement.EnumerateArray())
        {
            string tag = r.TryGetProperty("tag_name", out var t) ? (t.GetString() ?? "") : "";
            int rs = 0;
            if (r.TryGetProperty("assets", out var a))
                foreach (var x in a.EnumerateArray())
                    if (x.TryGetProperty("download_count", out var c)) rs += c.GetInt32();
            sum += rs;
            if (!string.IsNullOrEmpty(tag)) tags.Add($"{tag}: {rs}");
        }
        return (sum, tags);
    }

    private async Task<string> GetAllPulsarPrStatusesAsync()
    {
        using var resp = await _http.GetAsync($"{GhApi}/repos/StarCpt/PluginHub-SE2/pulls?state=all&per_page=30");
        if (!resp.IsSuccessStatusCode) return "-";
        var items = new List<string>();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        foreach (var pr in doc.RootElement.EnumerateArray())
        {
            if (!pr.TryGetProperty("user", out var u) || !u.TryGetProperty("login", out var l)) continue;
            if (!GhUser.Equals(l.GetString(), StringComparison.OrdinalIgnoreCase)) continue;
            int num = pr.GetProperty("number").GetInt32();
            bool merged = pr.TryGetProperty("merged_at", out var ma) && ma.ValueKind != JsonValueKind.Null;
            string state = pr.TryGetProperty("state", out var s) ? (s.GetString() ?? "open") : "open";
            string label = merged ? "MERGED" : state.ToUpperInvariant();
            _lastPrStates[num] = label;
            items.Add($"#{num}: {label}");
        }
        return items.Count > 0 ? string.Join("\n", items.OrderBy(x => x)) : "-";
    }

     private async Task<List<ModCardItem>> FetchSteamGuidesBatchAsync(string[] guideIds)
    {
        var result = new List<ModCardItem>();
        var fallbackTitles = new Dictionary<string, string>
        {
            ["3847134107"] = "[Мод / BepInEx 5] Планировщик построек",
            ["3847794683"] = "[SE2] Auto-Pull Welder & Blueprint Material",
            ["3848585310"] = "[Мод / BepInEx 5] Batch Build Planner & Live",
            ["3848589690"] = "[Мод / BepInEx 5] Base Storage Search and Pull",
            ["3848592572"] = "[Мод / BepInEx 5] Поиск по всем шкафам"
        };
        string apiHost = string.Join(".", "api", "steampowered", "com");
        string webHost = string.Join(".", "steamcommunity", "com");
        try
        {
            var form = new List<KeyValuePair<string, string>> { new("itemcount", guideIds.Length.ToString()) };
            for (int i = 0; i < guideIds.Length; i++) form.Add(new($"publishedfileids[{i}]", guideIds[i]));
            using var resp = await _http.PostAsync($"https://{apiHost}/ISteamRemoteStorage/GetPublishedFileDetails/v1/", new FormUrlEncodedContent(form));
            if (!resp.IsSuccessStatusCode) throw new Exception("HTTP " + (int)resp.StatusCode);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var details = doc.RootElement.GetProperty("response").GetProperty("publishedfiledetails");
            foreach (var item in details.EnumerateArray())
            {
                string gid = item.GetProperty("publishedfileid").GetString() ?? "";
                string apiTitle = item.TryGetProperty("title", out var t) ? (t.GetString() ?? "").Trim() : "";
                string title = !string.IsNullOrEmpty(apiTitle) ? apiTitle : (fallbackTitles.TryGetValue(gid, out var fb) ? fb : $"#{gid}");
                int views = item.TryGetProperty("views", out var v) ? v.GetInt32() : 0;
                int favs = item.TryGetProperty("favorited", out var f) ? f.GetInt32() : 0;
                int subs = item.TryGetProperty("subscriptions", out var s) ? s.GetInt32() : 0;
                string delta = TrackDelta("steam_" + gid, views, title, "нов. просмотров");
                if (favs > 0) TrackDelta("steam_fav_" + gid, favs, title, "в избранное");
                result.Add(new ModCardItem { Id = "steam_" + gid, Title = $"Steam • {title}", DeltaText = delta, Col1Label = "Просмотры", Col1Value = views.ToString(), Col2Label = "Избранное", Col2Value = favs.ToString(), Col3Label = "Подписки", Col3Value = subs.ToString(), FooterText = $"{webHost} • ID #{gid}", TargetUrl = $"https://{webHost}/sharedfiles/filedetails/?id={gid}" });
            }
        }
        catch (Exception ex)
        {
            foreach (var gid in guideIds)
            {
                string title = fallbackTitles.TryGetValue(gid, out var fb) ? fb : $"#{gid}";
                result.Add(new ModCardItem { Id = "steam_" + gid, Title = $"Steam • {title}", FooterText = "Ошибка Steam API: " + ex.Message, TargetUrl = $"https://{webHost}/sharedfiles/filedetails/?id={gid}" });
            }
        }
        return result;
    }

    private void LoadCachedCards()
    {
        try
        {
            string p = Path.Combine(AppContext.BaseDirectory, "cards_cache.json");
            if (!File.Exists(p)) return;
            var items = JsonSerializer.Deserialize<List<ModCardItem>>(File.ReadAllText(p));
            if (items != null && items.Count > 0) { Cards.Clear(); foreach (var i in items) Cards.Add(i); }
        }
        catch { }
    }

    private void SaveCachedCards(List<ModCardItem> items)
    {
        try { File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "cards_cache.json"), JsonSerializer.Serialize(items)); }
        catch { }
    }

    private static int ParseCompactViews(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        var m = Regex.Match(text.Replace("\u00A0", " "), @"(\d+(?:[.,]\d+)?)\s*([KkMmКкМм])?");
        if (!m.Success) return 0;
        string numStr = m.Groups.Cast<Group>().ElementAt(1).Value.Replace(",", ".");
        if (!double.TryParse(numStr, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out double val)) return 0;
        string suf = m.Groups.Cast<Group>().ElementAt(2).Value.ToUpperInvariant();
        if (suf == "K" || suf == "К") val *= 1000;
        else if (suf == "M" || suf == "М") val *= 1000000;
        return (int)Math.Round(val);
    }

    private static void ExtractShortsNodes(JsonElement el, List<(string Id, string Title, int Views)> list)
    {
        if (el.ValueKind == JsonValueKind.Object)
        {
            if (el.TryGetProperty("shortsLockupViewModel", out var sl))
            {
                string vid = "";
                if (sl.TryGetProperty("onTap", out var ot) && ot.TryGetProperty("innertubeCommand", out var ic) && ic.TryGetProperty("reelWatchEndpoint", out var rwe) && rwe.TryGetProperty("videoId", out var vProp))
                    vid = vProp.GetString() ?? "";
                string title = "Shorts";
                if (sl.TryGetProperty("overlayMetadata", out var om))
                {
                    if (om.TryGetProperty("primaryText", out var pt) && pt.TryGetProperty("content", out var ptc)) title = ptc.GetString() ?? title;
                    string viewsText = om.TryGetProperty("secondaryText", out var st) && st.TryGetProperty("content", out var stc) ? (stc.GetString() ?? "") : "";
                    int views = ParseCompactViews(viewsText);
                    if (!string.IsNullOrEmpty(vid) && !list.Any(x => x.Id == vid)) list.Add((vid, title, views));
                }
            }
            else if (el.TryGetProperty("reelItemRenderer", out var ri))
            {
                string vid = ri.TryGetProperty("videoId", out var vProp) ? (vProp.GetString() ?? "") : "";
                string title = ri.TryGetProperty("headline", out var hl) && hl.TryGetProperty("simpleText", out var hls) ? (hls.GetString() ?? "Shorts") : "Shorts";
                string viewsText = ri.TryGetProperty("viewCountText", out var vc) && vc.TryGetProperty("simpleText", out var vcs) ? (vcs.GetString() ?? "") : "";
                int views = ParseCompactViews(viewsText);
                if (!string.IsNullOrEmpty(vid) && !list.Any(x => x.Id == vid)) list.Add((vid, title, views));
            }
            foreach (var prop in el.EnumerateObject()) ExtractShortsNodes(prop.Value, list);
        }
        else if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray()) ExtractShortsNodes(item, list);
        }
    }

    private async Task<ModCardItem> FetchYouTubeChannelCardAsync()
    {
        string ytHost = string.Join(".", "www", "youtube", "com");
        string channelUrl = $"https://{ytHost}/@RJohnDev";
        string shortsUrl = $"{channelUrl}/shorts";
        try
        {
            using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(7));
            using var req = new HttpRequestMessage(HttpMethod.Get, shortsUrl);
            req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
            req.Headers.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9");
            req.Headers.TryAddWithoutValidation("Cookie", "CONSENT=YES+cb");
            using var resp = await _http.SendAsync(req, cts.Token);
            if (!resp.IsSuccessStatusCode) throw new Exception("HTTP " + (int)resp.StatusCode);
            string html = await resp.Content.ReadAsStringAsync(cts.Token);
            var mJson = Regex.Match(html, @"var\s+ytInitialData\s*=\s*(\{[\s\S]*?\});\s*</script>", RegexOptions.IgnoreCase);
            if (!mJson.Success) throw new Exception("ytInitialData не найден");
            using var doc = JsonDocument.Parse(mJson.Groups.Cast<Group>().ElementAt(1).Value);
            var shorts = new List<(string Id, string Title, int Views)>();
            ExtractShortsNodes(doc.RootElement, shorts);
            int totalViews = shorts.Sum(x => x.Views);
            string latestUrl = shorts.Count > 0 ? $"https://{ytHost}/shorts/{shorts.First().Id}" : shortsUrl;
            string summary = shorts.Count > 0 ? string.Join(" · ", shorts.Take(4).Select(x => $"{x.Views}")) : "Нет роликов";
            string delta = TrackDelta("yt_rjohndev_views", totalViews, "YouTube @RJohnDev", "нов. просмотров");
            return new ModCardItem
            {
                Id = "yt_rjohndev",
                Title = "YouTube • @RJohnDev",
                DeltaText = delta,
                Col1Label = "Видео",
                Col1Value = shorts.Count.ToString(),
                Col2Label = "Просмотры",
                Col2Value = totalViews.ToString(),
                Col3Label = "Ролики",
                Col3Value = summary,
                FooterText = shorts.Count > 0 ? $"{shorts.First().Title}" : $"{ytHost}/@RJohnDev",
                TargetUrl = latestUrl
            };
        }
        catch
        {
            return new ModCardItem
            {
                Id = "yt_rjohndev",
                Title = "YouTube • @RJohnDev",
                Col1Label = "Видео",
                Col1Value = "—",
                Col2Label = "Просмотры",
                Col2Value = "—",
                Col3Label = "Статус",
                Col3Value = "Резерв",
                FooterText = $"{ytHost}/@RJohnDev • Клик — открыть канал",
                TargetUrl = channelUrl
            };
        }
    }
        private void InitKworkMonitor()
    {
        KworkOrdersList.ItemsSource = KworkOrders;
        _kworkData = KworkStorage.Load();

        TxtMinBudget.Text = _kworkData.Settings.MinBudget.ToString();
        if (TxtMinHirePercent != null) TxtMinHirePercent.Text = _kworkData.Settings.MinHirePercent.ToString();
        TxtMaxOffers.Text = _kworkData.Settings.MaxOffers.ToString(); TxtMaxAgeHours.Text = _kworkData.Settings.MaxAgeHours.ToString();
        TxtKworkInterval.Text = _kworkData.Settings.CheckIntervalMinutes.ToString(); PwdKworkCookie.Password = _kworkData.Settings.SessionCookie;

        RebuildKworkList();

        _kworkTimer.Interval = TimeSpan.FromMinutes(Math.Max(1, _kworkData.Settings.CheckIntervalMinutes));
        _kworkTimer.Tick += async (_, _) => await RefreshKworkAsync();
        _kworkTimer.Start();
    }

    private void RebuildKworkList()
    {
        KworkOrders.Clear();
        foreach (var item in _kworkData.Orders.Where(o => !o.IsHidden).OrderByDescending(o => o.FoundAt))
            KworkOrders.Add(item);

        int newCount = KworkOrders.Count(o => o.IsNew);
        TabKwork.Header = newCount > 0 ? $"Биржа Kwork (+{newCount})" : "Биржа Kwork";
    }

    private async Task RefreshKworkAsync()
    {
        BtnKworkRefresh.IsEnabled = false;
        TxtKworkStatus.Text = "Проверка свежих заказов на Kwork...";
        try
        {
            var rawActive = await _kworkService.FetchRawActiveOrdersAsync(_kworkData.Settings.SelectedCategories);
            var activeById = rawActive.ToDictionary(x => x.Id, x => x);
            if (activeById.Count > 0)
            {
                foreach (var o in _kworkData.Orders.Where(x => !x.IsHidden))
                {
                    if (activeById.TryGetValue(o.Id, out var fresh))
                    {
                        o.OffersCount = fresh.OffersCount;
                        o.AgeHours = fresh.AgeHours;
                        o.PublishedText = fresh.PublishedText;
                        o.BuyerHirePercent = fresh.BuyerHirePercent;
                        o.BuyerProjectsCount = fresh.BuyerProjectsCount;
                        o.FoundAt = DateTime.Now;
                        if (_kworkData.Settings.MaxOffers > 0 && o.OffersCount > _kworkData.Settings.MaxOffers)
                        {
                            o.IsHidden = true;
                            o.IsNew = false;
                        }
                    }
                    else
                    {
                        o.IsHidden = true;
                        o.IsNew = false;
                    }
                }
            }

            var fetched = await _kworkService.FetchFilteredOrdersAsync(_kworkData.Settings, _kworkData.Orders);
            var existingIds = _kworkData.Orders.Select(o => o.Id).ToHashSet();
            int addedCount = 0;

            foreach (var order in fetched)
            {
                if (!existingIds.Contains(order.Id))
                {
                    order.FoundAt = DateTime.Now;
                    order.IsNew = true;
                    _kworkData.Orders.Add(order);
                    addedCount++;
                }
            }

            KworkStorage.Save(_kworkData);
            RebuildKworkList();

            var acc = await _kworkService.CheckAccountStatusAsync(_kworkData.Settings.SessionCookie); if (acc.HasCookie && acc.IsAuthorized) { BtnKworkMessages.Content = $"✉ {acc.UnreadMessages}"; BtnKworkMessages.Foreground = acc.UnreadMessages > 0 ? System.Windows.Media.Brushes.LightGreen : System.Windows.Media.Brushes.Gray; BtnKworkOrders.Content = $"📦 {acc.ActiveOrders}"; BtnKworkOrders.Foreground = acc.ActiveOrders > 0 ? System.Windows.Media.Brushes.Gold : System.Windows.Media.Brushes.Gray; if (acc.UnreadMessages > _lastUnreadMsgs || acc.ActiveOrders > _lastActiveOrders) PlayKworkAlertSound(); _lastUnreadMsgs = acc.UnreadMessages; _lastActiveOrders = acc.ActiveOrders; } else if (acc.HasCookie) { BtnKworkMessages.Content = "✉ !"; BtnKworkMessages.Foreground = System.Windows.Media.Brushes.Orange; } if (addedCount > 0) { PlayKworkAlertSound(); var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle; if (hwnd != IntPtr.Zero) FlashWindow(hwnd, true); }

            TxtKworkStatus.Text = $"Обновлено: {DateTime.Now:HH:mm:ss} • Новых: {addedCount} • В ленте: {KworkOrders.Count}";
        }
        catch (Exception ex)
        {
            TxtKworkStatus.Text = $"Ошибка проверки Kwork: {ex.Message}";
        }
        finally
        {
            BtnKworkRefresh.IsEnabled = true;
        }
    }
        private async void BtnKworkRefresh_Click(object sender, RoutedEventArgs e) => await RefreshKworkAsync();

    private void BtnTestSound_Click(object sender, RoutedEventArgs e) => PlayKworkAlertSound();

    private static void PlayKworkAlertSound()
    {
        try
        {
            int sampleRate = 44100;
            double dur1 = 0.18, dur2 = 0.24;
            int samples1 = (int)(sampleRate * dur1);
            int samples2 = (int)(sampleRate * dur2);
            int totalSamples = samples1 + samples2;
            int dataSize = totalSamples * 2;
            using var ms = new MemoryStream(44 + dataSize);
            using var bw = new BinaryWriter(ms);
            bw.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
            bw.Write(36 + dataSize);
            bw.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt "));
            bw.Write(16);
            bw.Write((short)1);
            bw.Write((short)1);
            bw.Write(sampleRate);
            bw.Write(sampleRate * 2);
            bw.Write((short)2);
            bw.Write((short)16);
            bw.Write(System.Text.Encoding.ASCII.GetBytes("data"));
            bw.Write(dataSize);
            for (int i = 0; i < totalSamples; i++)
            {
                bool first = i < samples1;
                double freq = first ? 880.0 : 1175.0;
                int localIdx = first ? i : (i - samples1);
                int localLen = first ? samples1 : samples2;
                double env = Math.Min(1.0, localIdx / (sampleRate * 0.01)) * (1.0 - (double)localIdx / localLen);
                double sample = Math.Sin(2.0 * Math.PI * freq * i / sampleRate) * 0.45 * env;
                bw.Write((short)(sample * short.MaxValue));
            }
            ms.Position = 0;
            using var player = new System.Media.SoundPlayer(ms);
            player.PlaySync();
        }
        catch { }
    }

    private void BtnKworkSaveFilters_Click(object sender, RoutedEventArgs e)
    {
        if (TxtMinHirePercent != null && int.TryParse(TxtMinHirePercent.Text, out int mhp)) _kworkData.Settings.MinHirePercent = Math.Clamp(mhp, 0, 100);
        if (int.TryParse(TxtMinBudget.Text, out int minB)) _kworkData.Settings.MinBudget = Math.Max(0, minB);
        if (int.TryParse(TxtMaxOffers.Text, out int maxO)) _kworkData.Settings.MaxOffers = Math.Max(1, maxO); if (int.TryParse(TxtMaxAgeHours.Text, out int maxAge)) _kworkData.Settings.MaxAgeHours = Math.Max(0, maxAge);
        if (int.TryParse(TxtKworkInterval.Text, out int interval))
        {
            _kworkData.Settings.CheckIntervalMinutes = Math.Clamp(interval, 1, 60);
            _kworkTimer.Interval = TimeSpan.FromMinutes(_kworkData.Settings.CheckIntervalMinutes);
        }

        KworkStorage.Save(_kworkData);
        foreach (var o in _kworkData.Orders.Where(x => !x.IsHidden)) { double curAge = o.AgeHours + (DateTime.Now - o.FoundAt).TotalHours; int effB = Math.Max(o.BudgetDesired, o.BudgetMax); if ((effB > 0 && effB < _kworkData.Settings.MinBudget) || (_kworkData.Settings.MaxOffers > 0 && o.OffersCount > _kworkData.Settings.MaxOffers) || (_kworkData.Settings.MaxAgeHours > 0 && curAge > _kworkData.Settings.MaxAgeHours)) { o.IsHidden = true; o.IsNew = false; } } KworkStorage.Save(_kworkData); RebuildKworkList(); TxtKworkStatus.Text = "Настройки применены к ленте";
    }

    private void BtnKworkOpen_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: KworkOrderItem item })
        {
            item.IsNew = false;
            KworkStorage.Save(_kworkData);
            RebuildKworkList();
            Process.Start(new ProcessStartInfo(item.Url) { UseShellExecute = true });
        }
    }

    private void BtnKworkCopyReply_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: KworkOrderItem item })
        {
            string reply = KworkService.BuildResponseTemplate(item);
            System.Windows.Clipboard.SetText(reply);
            item.IsNew = false;
            KworkStorage.Save(_kworkData);
            RebuildKworkList();
            TxtKworkStatus.Text = $"Шаблон отклика скопирован в буфер для: «{item.Title}»";
        }
    }

    private void BtnKworkHide_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: KworkOrderItem item })
        {
            item.IsNew = false;
            item.IsHidden = true;
            KworkStorage.Save(_kworkData);
            RebuildKworkList();
        }
    }

    private void BtnKworkClearRead_Click(object sender, RoutedEventArgs e)
    {
        foreach (var o in _kworkData.Orders.Where(o => !o.IsNew))
            o.IsHidden = true;

        KworkStorage.Save(_kworkData);
        RebuildKworkList();
        TxtKworkStatus.Text = "Просмотренные заявки скрыты из ленты";
    }


    private void BtnKworkToggleCookie_Click(object sender, RoutedEventArgs e) =>
        KworkCookiePanel.Visibility = KworkCookiePanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

    private void BtnKworkSaveCookie_Click(object sender, RoutedEventArgs e)
    {
        _kworkData.Settings.SessionCookie = PwdKworkCookie.Password.Trim();
        KworkStorage.Save(_kworkData);
        KworkCookiePanel.Visibility = Visibility.Collapsed;
        TxtKworkStatus.Text = "Cookie сессии Kwork сохранены";
    }

    private void BtnKworkMessages_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("https://kwork.ru/inbox") { UseShellExecute = true });

    private void BtnKworkOrders_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("https://kwork.ru/orders") { UseShellExecute = true });
}






