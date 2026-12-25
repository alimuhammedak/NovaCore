using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace NovaCore.Api.Tests.Architecture;

/// <summary>
/// EF Core logs every SQL statement at Information, and the outbox dispatcher queries each module's outbox every five
/// seconds: an idle generated host would send its log backend some 35,000 statements a day per module. The template sets
/// the level the Serilog add-on has in code.
/// </summary>
public partial class TemplateLogLevelTests
{
    private static readonly JsonDocumentOptions WithComments = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    [Fact]
    public void A_generated_host_does_not_log_every_sql_statement()
    {
        var path = Path.Combine(Solution.RootDirectory, "src/Templates/NovaCore.Templates/content/novacore/src/Api/MyService.Api/appsettings.json");
        using var settings = JsonDocument.Parse(ElseBranch().Replace(File.ReadAllText(path), ""), WithComments);

        var levels = settings.RootElement.GetProperty("Logging").GetProperty("LogLevel");

        Assert.True(levels.TryGetProperty("Microsoft.EntityFrameworkCore", out var level), "No level for EF Core.");
        Assert.Equal("Warning", level.GetString());
    }

    // The template's conditionals are comments to a JSON reader, which would see both branches of one.
    [GeneratedRegex("//#else.*?//#endif", RegexOptions.Singleline | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ElseBranch();
}
