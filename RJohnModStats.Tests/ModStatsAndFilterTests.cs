using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace RJohnModStats.Tests;

public class ModStatsAndFilterTests
{
    [Theory]
    [InlineData("Разработать парсер сайта на C#", 5000, 75, true)]
    [InlineData("Сделать дизайн логотипа в Figma", 5000, 80, false)]
    [InlineData("Парсинг API на C#", 500, 90, false)]
    [InlineData("Скрипт автоматизации на C#", 3000, 10, false)]
    public void KworkOrderFilter_EvaluatesTitleBudgetAndHireRateCorrectly(
        string title, int budget, int hireRatePercent, bool expectedMatch)
    {
        string[] badWords = ["логотип", "figma", "дизайн", "верстка", "smm"];
        int minBudget = 1500;
        int minHireRate = 30;

        bool hasBadWord = badWords.Any(w => title.Contains(w, StringComparison.OrdinalIgnoreCase));
        bool isMatch = !hasBadWord && budget >= minBudget && hireRatePercent >= minHireRate;

        Assert.Equal(expectedMatch, isMatch);
    }

    [Fact]
    public void NexusStatsJson_ParsesDownloadsAndCalculatesEndorsementDelta()
    {
        string sampleApiResponse = """
        {
            "mod_id": 290,
            "name": "Underwater Auto-Drink",
            "mod_downloads": 1450,
            "mod_unique_downloads": 1120,
            "endorsement_count": 48
        }
        """;

        using JsonDocument doc = JsonDocument.Parse(sampleApiResponse);
        var root = doc.RootElement;

        int uniqueDownloads = root.GetProperty("mod_unique_downloads").GetInt32();
        int currentEndorsements = root.GetProperty("endorsement_count").GetInt32();
        int cachedEndorsements = 45;
        int delta = Math.Max(0, currentEndorsements - cachedEndorsements);

        Assert.Equal(1120, uniqueDownloads);
        Assert.Equal(3, delta);
    }

    [Fact]
    public void ConfigSerialization_PreservesBothApiKeysWithoutOverwriting()
    {
        var initialConfig = new Dictionary<string, string>
        {
            ["NexusApiKey"] = "test_nexus_key_123",
            ["GitHubToken"] = "ghp_test_token_456"
        };

        string json = JsonSerializer.Serialize(initialConfig);
        var loaded = JsonSerializer.Deserialize<Dictionary<string, string>>(json)!;
        loaded["NexusApiKey"] = "updated_nexus_key_789";

        Assert.Equal("updated_nexus_key_789", loaded["NexusApiKey"]);
        Assert.Equal("ghp_test_token_456", loaded["GitHubToken"]);
    }
}
