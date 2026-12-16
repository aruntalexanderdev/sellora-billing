using System.Text.RegularExpressions;
using Sellora.Domain.Features;

namespace Sellora.Tests.Platform;

/// <summary>
/// backend/db/validation/V__company-features.sql is a blocking deploy check with its own list of allowed feature codes. It must list exactly the
/// codes of <see cref="CompanyFeatureCatalog"/>: a code missing there blocks the next deploy as soon as a company switches that feature on
/// (it happened with PaymentGateway on claude-dev).
/// </summary>
public class CompanyFeatureValidationScriptTests
{
    private static string Read()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "backend", "db", "validation", "V__company-features.sql");
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
        }
        throw new FileNotFoundException("backend/db/validation/V__company-features.sql");
    }

    [Fact]
    public void AllowedCodes_AreExactlyTheCatalogCodes()
    {
        var sql = string.Join('\n', Read().Replace("\r", "").Split('\n').Where(l => !l.TrimStart().StartsWith("--")));
        var list = Regex.Match(sql, @"NOT\s+IN\s*\(([^)]*)\)", RegexOptions.IgnoreCase);
        Assert.True(list.Success, "V__company-features.sql must filter with NOT IN (...).");

        var allowed = Regex.Matches(list.Groups[1].Value, @"'([^']+)'").Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal).ToList();

        Assert.Equal(CompanyFeatureCatalog.All.Select(f => f.Code).Order(StringComparer.Ordinal).ToList(), allowed);
    }
}
