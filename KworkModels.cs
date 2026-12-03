using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;

namespace RJohnModStats;

public class KworkOrderItem
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string Category { get; set; } = "";
    public int BudgetDesired { get; set; }
    public int BudgetMax { get; set; }
    public string PublishedText { get; set; } = ""; public string BuyerId { get; set; } = ""; public double AgeHours { get; set; } = 0;
    public int BuyerProjectsCount { get; set; }
    public int BuyerHirePercent { get; set; }
    public int OffersCount { get; set; }
    public string Url { get; set; } = "";
    public DateTime FoundAt { get; set; } = DateTime.Now;
    public bool IsNew { get; set; } = true;
    public bool IsHidden { get; set; } = false;

    [JsonIgnore]
    public string BudgetDisplay => BudgetMax > BudgetDesired && BudgetMax > 0
        ? (BudgetDesired > 0 ? $"{BudgetDesired:N0} – {BudgetMax:N0} ₽" : $"до {BudgetMax:N0} ₽")
        : (BudgetDesired > 0 ? $"{BudgetDesired:N0} ₽" : "Договорная");

    [JsonIgnore]
    public string BuyerStatsDisplay => $"Заказчик: {BuyerProjectsCount} пр. • Нанято: {BuyerHirePercent}%";

    [JsonIgnore]
    public string OffersDisplay => $"Откликов: {OffersCount}";

    [JsonIgnore]
    public Visibility NewBadgeVisibility => IsNew ? Visibility.Visible : Visibility.Collapsed;
}

public class KworkFilterSettings
{
    public int MinHirePercent { get; set; } = 35;
    public string SelectedCategories { get; set; } = "11,41,83,255,44";
    public int MinBudget { get; set; } = 1500;
    public int MaxOffers { get; set; } = 12; public int MaxAgeHours { get; set; } = 3; public string SessionCookie { get; set; } = "";
    public int CheckIntervalMinutes { get; set; } = 3;
    public bool OnlyWhitelist { get; set; } = false;
    public string WhitelistWords { get; set; } = "C#, .NET, Unity, парсер, API, WPF, WinForms, утилита, скрипт, BepInEx, бот, автоматизация";
    public string BlacklistWords { get; set; } = "ПЛК, ОВЕН, 1С, Bitrix, Битрикс, WordPress, Android, iOS, верстка, логотип";
}

public class KworkAccountStatus { public bool HasCookie { get; set; } public bool IsAuthorized { get; set; } public int UnreadMessages { get; set; } public int ActiveOrders { get; set; } } public class KworkFeedData
{
    public KworkFilterSettings Settings { get; set; } = new();
    public List<KworkOrderItem> Orders { get; set; } = new();
}

public static class KworkStorage
{
    private static readonly string FilePath = Path.Combine(AppContext.BaseDirectory, "kwork_feed.json");
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public static KworkFeedData Load()
    {
        if (!File.Exists(FilePath)) return new KworkFeedData();
        try
        {
            var json = File.ReadAllText(FilePath);
            return JsonSerializer.Deserialize<KworkFeedData>(json) ?? new KworkFeedData();
        }
        catch
        {
            return new KworkFeedData();
        }
    }

    public static void Save(KworkFeedData data)
    {
        if (data.Orders.Count > 500)
            data.Orders = data.Orders.OrderByDescending(o => o.FoundAt).Take(500).ToList();

        File.WriteAllText(FilePath, JsonSerializer.Serialize(data, JsonOpts));
    }
}

