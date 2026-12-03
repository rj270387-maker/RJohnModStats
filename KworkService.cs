using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace RJohnModStats;

public class KworkService
{
    private readonly HttpClient _http;

    private static readonly string[] TargetCategories =
    {
        "парсер", "скрипт", "программ", "разработка игр", "десктоп", "бот"
    };

    public KworkService()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli
        };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "ru-RU,ru;q=0.9");
    }

    public async Task<List<KworkOrderItem>> FetchRawActiveOrdersAsync(string? categoriesCsv = null)
    {
        var rawOrders = new List<KworkOrderItem>();
        string host = string.Join(".", "kwork", "ru");
        var cats = (string.IsNullOrWhiteSpace(categoriesCsv) ? "11,41,83,255,44" : categoriesCsv)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var cat in cats)
        {
            try
            {
                string html = await _http.GetStringAsync($"https://{host}/projects?c={cat}&page=1");
                var parsed = ParseFromStateData(html);
                if (parsed.Count == 0) parsed = ParseFromHtmlFallback(html);
                rawOrders.AddRange(parsed);
                await Task.Delay(1500);
            }
            catch { }
        }
        return rawOrders.GroupBy(o => o.Id).Select(g => g.First()).ToList();
    }

    public async Task<List<KworkOrderItem>> FetchFilteredOrdersAsync(KworkFilterSettings settings, IEnumerable<KworkOrderItem>? history = null)
    {
        var rawOrders = await FetchRawActiveOrdersAsync(settings.SelectedCategories);
        return rawOrders
            .GroupBy(o => string.IsNullOrEmpty(o.BuyerId) ? o.Id : o.BuyerId)
            .Where(g => !(g.Count() >= 3 && g.All(x => Math.Max(x.BudgetDesired, x.BudgetMax) <= 1500)))
            .SelectMany(g => g)
            .Where(o => IsOrderSuitable(o, settings, history))
            .ToList();
    }

    private List<KworkOrderItem> ParseFromStateData(string html)
    {
        var list = new List<KworkOrderItem>();
        int marker = html.IndexOf("window.stateData");
        if (marker < 0) return list;
        int start = html.IndexOf('{', marker);
        if (start < 0) return list;

        int depth = 0, end = -1;
        bool inStr = false;
        for (int i = start; i < html.Length; i++)
        {
            char c = html[i];
            if (c == '"' && html[i - 1] != '\\') inStr = !inStr;
            if (inStr) continue;
            if (c == '{') depth++;
            else if (c == '}' && --depth == 0) { end = i; break; }
        }
        if (end < 0) return list;

        try
        {
            using var doc = JsonDocument.Parse(html.Substring(start, end - start + 1));

            if (!TryFindWantsArray(doc.RootElement, out var wantsArray)) return list;

            foreach (var w in wantsArray.EnumerateArray())
            {
                string id = GetStringOrInt(w, "id");
                if (string.IsNullOrEmpty(id)) continue;

                string title = WebUtility.HtmlDecode(GetStringOrInt(w, "name"));
                string desc = WebUtility.HtmlDecode(Regex.Replace(GetStringOrInt(w, "description"), "<.*?>", " "));
                int price = GetInt(w, "priceLimit");
                int maxPrice = GetInt(w, "possiblePriceLimit");
                int offers = GetFirstPositiveInt(w, "kwork_count", "offers_count", "proposals_count", "wants_offers_count"); if (offers == 0) offers = ExtractOffersFromHtmlCard(html, id);
                string timeLeft = GetStringOrInt(w, "timeLeft"); string dateCreate = GetStringOrInt(w, "date_create"); double ageHours = CalcAgeHours(dateCreate, timeLeft); string published = ageHours >= 0 ? $"Возраст: {ageHours:0.#} ч. ({timeLeft})" : timeLeft;
                if (string.IsNullOrWhiteSpace(published)) published = GetStringOrInt(w, "date_create");

                string catName = "";
                if (w.TryGetProperty("category", out var catObj) && catObj.ValueKind == JsonValueKind.Object)
                    catName = GetStringOrInt(catObj, "name");
                if (string.IsNullOrWhiteSpace(catName))
                    catName = (GetStringOrInt(w, "category_id") switch { "80" => "Парсеры", "81" => "Скрипты", "41" => "Программы на заказ", "83" => "Разработка игр", _ => GetStringOrInt(w, "categoryName") });

                string buyerId = ""; int buyerProjects = 0, buyerHire = 0;
                if (w.TryGetProperty("user", out var uObj) && uObj.ValueKind == JsonValueKind.Object) { if (uObj.TryGetProperty("data", out var dObj) && dObj.ValueKind == JsonValueKind.Object) uObj = dObj; } if (uObj.ValueKind == JsonValueKind.Object)
                {
                    buyerId = GetStringOrInt(uObj, "id"); buyerProjects = GetInt(uObj, "wants_count");
                    buyerHire = GetInt(uObj, "wants_hired_percent");
                }

                list.Add(new KworkOrderItem
                {
                    Id = id,
                    Title = title.Trim(),
                    Description = Regex.Replace(desc, @"\s+", " ").Trim(),
                    Category = string.IsNullOrWhiteSpace(catName) ? "Разработка и IT" : catName,
                    BudgetDesired = price,
                    BudgetMax = maxPrice,
                    PublishedText = string.IsNullOrWhiteSpace(published) ? "Свежий" : published, BuyerId = buyerId, AgeHours = ageHours,
                    BuyerProjectsCount = buyerProjects,
                    BuyerHirePercent = buyerHire,
                    OffersCount = offers,
                    Url = $"https://kwork.ru/projects/{id}/view"
                });
            }
        }
        catch { }

        return list;
    }

    private List<KworkOrderItem> ParseFromHtmlFallback(string html)
    {
        var list = new List<KworkOrderItem>();
        var cardMatches = Regex.Matches(html, @"data-project-id=""(\d+)""[\s\S]*?(?=data-project-id=""|</section>)", RegexOptions.IgnoreCase);
        foreach (Match m in cardMatches)
        {
            string id = m.Groups[1].Value;
            string block = m.Value;
            var titleMatch = Regex.Match(block, @"href=""/projects/\d+/view""[^>]*>([\s\S]*?)</a>");
            string title = titleMatch.Success ? WebUtility.HtmlDecode(Regex.Replace(titleMatch.Groups[1].Value, "<.*?>", "")).Trim() : $"Проект #{id}";

            var priceMatch = Regex.Match(block, @"(\d[\d\s]{1,8})\s*₽");
            int price = 0;
            if (priceMatch.Success)
                int.TryParse(Regex.Replace(priceMatch.Groups[1].Value, @"\s+", ""), out price);

            list.Add(new KworkOrderItem
            {
                Id = id,
                Title = title,
                Category = "Разработка и IT",
                BudgetDesired = price,
                PublishedText = "Свежий",
                Url = $"https://kwork.ru/projects/{id}/view"
            });
        }
        return list;
    }

    private bool IsOrderSuitable(KworkOrderItem o, KworkFilterSettings s, IEnumerable<KworkOrderItem>? history)
    {
        string fullTxt = ((o.Title ?? "") + " " + (o.Description ?? "")).ToLowerInvariant();
            string[] badWords = {
            "программа просмотр",
            // Добавлено 03.12.2026
            "договор оферт",
            "настройка vps",
            "просмотр трансляц",
            "взаимного обмена действиями",
            "видеомедиаплатформ",
                // Юридические, патентные и брокерские услуги
                "патент", "продажа тм", "товарн", "юрист",

                // Продажи, лидогенерация, маркетинг и инвестиции
                "авитолог", "лидогенерац", "маркетолог", "менеджер", "отдел продаж",
                "поиск инвестор", "поиск покупател", "привлечение инвестор",
                "привлечение клиент", "привлечь клиентов", "развитие продаж",
                "реклам", "таргет", "холодные звонк", "холодных звонк", "яндекс директ",

                // Дизайн, брендинг, SEO и копирайтинг
                "баннер", "дизайн", "копирайт", "логотип", "сео", "смм", "seo", "smm",

                // САПР, 3D-моделирование и чертежи
                "3d модел", "3d-модел", "autocad", "nanocad", "solidworks",
                "автокад", "зубчат", "компас 3d", "компас-3d", "чертеж", "чертёж",

                // Образование и методические материалы
                "дипломн", "егэ", "курсов", "методическ", "огэ", "реферат",

                // Строительство и сметная документация
                "исполнительн", "проектная документац", "проектно-сметн",
                "смета", "сметн", "смету", "сметы",

                // Видеомонтаж и контентные комбайны
                "capcut", "reels", "shorts", "tiktok", "монтаж видео", "рилс", "тикток",

                // Бухгалтерия и непрофильные CMS
                "1с унф", "бухгалтер", "ефс-1", "wordpress"
            };
                if (badWords.Any(w => fullTxt.Contains(w))) return false;
        if (s.MinHirePercent > 0 && o.BuyerProjectsCount > 1 && o.BuyerHirePercent < s.MinHirePercent) return false;
        int effectiveBudget = Math.Max(o.BudgetDesired, o.BudgetMax);
        if (effectiveBudget > 0 && effectiveBudget < s.MinBudget) return false;
        if (s.MaxOffers > 0 && o.OffersCount > s.MaxOffers) return false;
        if (o.BuyerProjectsCount >= 2 && o.BuyerHirePercent == 0) return false; if (s.MaxAgeHours > 0 && o.AgeHours > s.MaxAgeHours) return false; if (!string.IsNullOrEmpty(o.BuyerId) && history != null && history.Count(h => h.IsHidden && h.BuyerId == o.BuyerId) >= 2) return false;

        string fullText = $"{o.Title} {o.Description} {o.Category}".ToLowerInvariant(); string[] spamHuge = { "браузер", "поисковик", "видеомедиаплатформа", "сервис-приложение", "магазин приложений", "медиаплатформа", "разработать игру", "создать игру", "соцсеть", "маркетплейс", "аналог youtube", "аналог steam", "игру" }; if (effectiveBudget > 0 && effectiveBudget <= 1500 && spamHuge.Any(x => o.Title.ToLowerInvariant().Contains(x))) return false;

        var blackWords = SplitWords(s.BlacklistWords);
        if (blackWords.Any(bw => fullText.Contains(bw))) return false;

        var whiteWords = SplitWords(s.WhitelistWords);
        bool matchesWhite = whiteWords.Any(ww => fullText.Contains(ww));
        bool matchesCategory = TargetCategories.Any(tc => o.Category.ToLowerInvariant().Contains(tc));

        if (s.OnlyWhitelist) return matchesWhite;
        return matchesCategory || matchesWhite;
    }

    public static string BuildResponseTemplate(KworkOrderItem order)
    {
        string lower = $"{order.Title} {order.Category}".ToLowerInvariant();
        string focus = lower.Contains("парсер")
            ? "разработке быстрых и стабильных парсеров на C# (.NET) с обходом ограничений и выгрузкой в нужный формат (Excel, CSV, JSON, БД)"
            : lower.Contains("игр") || lower.Contains("unity") || lower.Contains("bepinex")
                ? "разработке на C# / Unity, создании плагинов (BepInEx / Harmony) и игровой логики"
                : "разработке десктоп-утилит (WPF / WinForms), скриптов автоматизации и интеграций по API на C# (.NET)";

        return $"Здравствуйте! Заинтересовал ваш проект «{order.Title}».\n\n" +
               $"Специализируюсь на {focus}. Готов реализовать задачу под ключ: с понятным интерфейсом, обработкой ошибок и подробной инструкцией по запуску.\n\n" +
               $"Работаю официально как самозанятый (при необходимости сформирую чек из приложения «Мой налог»).\n\n" +
               $"Подскажите, пожалуйста, есть ли уже готовое ТЗ или пример входных/выходных данных, чтобы я мог точно оценить сроки и стоимость?";
    }

    private static List<string> SplitWords(string csv) =>
        csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
           .Select(w => w.ToLowerInvariant())
           .Where(w => w.Length > 0)
           .ToList();

    private static bool TryFindWantsArray(JsonElement el, out JsonElement wants)
    {
        wants = default;
        if (el.ValueKind != JsonValueKind.Object) return false;
        if (el.TryGetProperty("wants", out var w) && w.ValueKind == JsonValueKind.Array)
        {
            wants = w;
            return true;
        }
        foreach (var prop in el.EnumerateObject())
        {
            if (prop.Value.ValueKind == JsonValueKind.Object && TryFindWantsArray(prop.Value, out wants))
                return true;
        }
        return false;
    }

    private static string GetStringOrInt(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var p)) return "";
        return p.ValueKind == JsonValueKind.String ? (p.GetString() ?? "") : p.ToString();
    }

    private static int GetInt(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var p)) return 0;
        if (p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out int v)) return v;
        if (p.ValueKind == JsonValueKind.String && int.TryParse(p.GetString(), out int sv)) return sv;
        return 0;
    }

    private static int GetFirstPositiveInt(JsonElement el, params string[] names)
    {
        foreach (var n in names) { int v = GetInt(el, n); if (v > 0) return v; }
        return 0;
    }

    private static int ExtractOffersFromHtmlCard(string html, string id)
    {
        var m = Regex.Match(html, $@"data-project-id=""{id}""[\s\S]{{0,3500}}?Предложений:\s*(\d+)", RegexOptions.IgnoreCase);
        return m.Success && int.TryParse(m.Groups[1].Value, out int v) ? v : 0;
    }

    private static double CalcAgeHours(string dateCreate, string timeLeft)
    {
        if (DateTime.TryParse(dateCreate, out var createdMsk))
        {
            var nowMsk = DateTime.UtcNow.AddHours(3);
            double diff = (nowMsk - createdMsk).TotalHours;
            if (diff >= 0 && diff < 720) return Math.Round(diff, 1);
        }
        int d = 0, h = 0, min = 0;
        var md = Regex.Match(timeLeft, @"(\d+)\s*д"); if (md.Success) int.TryParse(md.Groups[1].Value, out d);
        var mh = Regex.Match(timeLeft, @"(\d+)\s*ч"); if (mh.Success) int.TryParse(mh.Groups[1].Value, out h);
        var mm = Regex.Match(timeLeft, @"(\d+)\s*мин"); if (mm.Success) int.TryParse(mm.Groups[1].Value, out min);
        double rem = d * 24.0 + h + min / 60.0;
        if (rem <= 0) return -1;
        double total = rem <= 24 ? 24 : (rem <= 72 ? 72 : 120);
        return Math.Round(Math.Max(0, total - rem), 1);
    }

    public async Task<KworkAccountStatus> CheckAccountStatusAsync(string cookie)
    {
        var res = new KworkAccountStatus { HasCookie = !string.IsNullOrWhiteSpace(cookie) };
        if (!res.HasCookie) return res;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://kwork.ru/inbox");
            req.Headers.TryAddWithoutValidation("Cookie", cookie.Trim());
            using var resp = await _http.SendAsync(req);
            string html = await resp.Content.ReadAsStringAsync();
            if (html.Contains("\"user_id\":null") || !html.Contains("inbox")) return res;
            res.IsAuthorized = true;
            var mMsg = Regex.Match(html, @"""unread(?:_dialog|_messages)?_count""\s*:\s*""?(\d+)""?");
            if (mMsg.Success && int.TryParse(mMsg.Groups[1].Value, out int msgs)) res.UnreadMessages = msgs;
            var mOrd = Regex.Match(html, @"""(?:active_)?orders_count""\s*:\s*""?(\d+)""?");
            if (mOrd.Success && int.TryParse(mOrd.Groups[1].Value, out int ords)) res.ActiveOrders = ords;
        }
        catch { }
        return res;
    }
}





