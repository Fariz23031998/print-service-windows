using System.Text.Json;
using PrintService.Config;
using PrintService.Gateway;
using Xunit;

namespace PrintService.Tests;

public class AppVersionTests
{
    [Fact]
    public void Version_matches_assembly_version()
    {
        var assemblyVersion = typeof(AppVersion).Assembly.GetName().Version!;

        Assert.Equal(assemblyVersion.ToString(3), AppVersion.Version);
    }

    [Fact]
    public void Display_includes_short_commit_when_known()
    {
        if (AppVersion.Commit is null)
        {
            Assert.Equal(AppVersion.Version, AppVersion.Display);
            return;
        }

        Assert.True(AppVersion.Commit.Split('-')[0].Length <= 7);
        Assert.Equal($"{AppVersion.Version} ({AppVersion.Commit})", AppVersion.Display);
    }

    [Fact]
    public void Auth_envelope_serializes_agent_version()
    {
        var json = JsonSerializer.Serialize(
            new Envelope { Type = "auth", AgentVersion = AppVersion.Version },
            ProtocolJson.Options);

        using var doc = JsonDocument.Parse(json);
        Assert.Equal(AppVersion.Version, doc.RootElement.GetProperty("agentVersion").GetString());
    }
}
