using Xunit;

namespace NovaCore.Api.Tests.Architecture;

/// <summary>
/// The .NET tool manifests, the repository's and the template's, are in a <c>.config</c> folder. The SDK finds one next to
/// it too, but Dependabot looks only there, so the tools of a manifest elsewhere would silently never be updated.
/// </summary>
public class DotNetToolManifestTests
{
    [Theory]
    [InlineData("")]
    [InlineData("src/Templates/NovaCore.Templates/content/novacore")]
    public void The_tool_manifest_is_where_Dependabot_looks(string project)
    {
        var directory = Path.Combine(Solution.RootDirectory, project);

        Assert.True(File.Exists(Path.Combine(directory, ".config", "dotnet-tools.json")));
        Assert.False(File.Exists(Path.Combine(directory, "dotnet-tools.json")));
    }
}
