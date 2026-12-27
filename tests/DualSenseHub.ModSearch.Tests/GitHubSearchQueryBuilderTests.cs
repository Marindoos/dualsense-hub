using DualSenseHub.Core.Models;

namespace DualSenseHub.ModSearch.Tests;

public sealed class GitHubSearchQueryBuilderTests
{
    private const string ScopeQualifier = " in:name,description,topics";

    [Fact]
    public void Build_ByAppIdOnlyUsesAllAllowedOrOperators()
    {
        var query = GitHubSearchQueryBuilder.Build(new ModSearchRequest(null, 42));

        Assert.Equal(
            "42 (\"dualsense\" OR \"adaptive triggers\" OR \"haptic feedback\" OR \"playstation icons\" OR \"controller speaker\" OR \"gyroscope\") in:name,description,topics",
            query);
        Assert.Equal(5, CountOrOperators(query));
        Assert.True(RemoveScope(query).Length <= 256);
    }

    [Fact]
    public void Build_ScopesSearchToApiMetadataAndNeverReadme()
    {
        var query = GitHubSearchQueryBuilder.Build(new ModSearchRequest("Hades", 1145360));

        Assert.EndsWith(" in:name,description,topics", query, StringComparison.Ordinal);
        Assert.DoesNotContain("readme", query, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Build_WithIdentityAndManyKeywordsStaysWithinApiLimits()
    {
        var longGameName = new string('G', ModSearchRequest.MaxGameNameLength);
        var keywords = Enumerable.Range(1, ModSearchRequest.MaxKeywords)
            .Select(index => $"keyword-{index}-" + new string('k', ModSearchRequest.MaxKeywordLength - 12))
            .ToArray();
        var request = new ModSearchRequest(longGameName, 123456, keywords);

        var query = GitHubSearchQueryBuilder.Build(request);

        Assert.EndsWith(ScopeQualifier, query, StringComparison.Ordinal);
        Assert.True(RemoveScope(query).Length <= 256);
        Assert.InRange(CountOrOperators(query), 1, 5);
        Assert.Contains($"(\"{longGameName}\" OR 123456)", query, StringComparison.Ordinal);
        Assert.Contains("keyword 1 ", query, StringComparison.Ordinal);
        Assert.DoesNotContain("keyword 8 ", query, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_SanitizesQuotesBackslashesAndDuplicates()
    {
        var request = new ModSearchRequest(
            "Hades \"Deluxe\"",
            7,
            ["DualSense", "adaptive triggers", "bad\"word\\path"]);

        var query = GitHubSearchQueryBuilder.Build(request);

        Assert.Equal(
            "(\"Hades Deluxe\" OR 7) (\"dualsense\" OR \"adaptive triggers\" OR \"bad word path\" OR \"haptic feedback\" OR \"playstation icons\") in:name,description,topics",
            query);
        Assert.Equal(1, CountOccurrences(query, "\"dualsense\""));
        Assert.Equal(1, CountOccurrences(query, "\"adaptive triggers\""));
    }

    private static string RemoveScope(string query)
    {
        return query.EndsWith(ScopeQualifier, StringComparison.Ordinal)
            ? query[..^ScopeQualifier.Length]
            : query;
    }

    private static int CountOrOperators(string query)
    {
        return CountOccurrences(query, " OR ");
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }
}
