using System.Collections.Generic;
using System.Linq;

using DTAClient.Domain.Multiplayer;

using Xunit;

namespace ClientCore.Tests.Multiplayer;

public class PlayerExtraOptionsTests
{
    private static readonly string[] allTeams = ["A", "B", "C", "D", "E", "F", "G", "H"];

    private static PlayerExtraOptions WithMappings(IEnumerable<string> teams) => new()
    {
        IsForceRandomStarts = true,
        IsUseTeamStartMappings = true,
        TeamStartMappings = teams.Select((team, index) => new TeamStartMapping { Team = team, Start = index + 1 }).ToList(),
    };

    [Fact]
    public void EightStartMessageIsUnchanged()
    {
        PlayerExtraOptions options = WithMappings(["A", "B", "x", "-", "C", "D", "A", "B"]);

        // The format clients have always sent: five flags, then one team per start.
        Assert.Equal("PEO 00011;A,B,x,-,C,D,A,B", options.ToCncnetMessage());
        Assert.Equal("PEOPTS 00011;A,B,x,-,C,D,A,B", options.ToLanMessage());
    }

    [Fact]
    public void ThirtyStartsAndTeamsAToHSurviveTheRoundTrip()
    {
        List<string> teams = Enumerable.Range(0, 30)
            .Select(i => i % 10 == 9 ? TeamStartMapping.NO_PLAYER : i % 10 == 8 ? TeamStartMapping.NO_TEAM : allTeams[i % 8])
            .ToList();

        PlayerExtraOptions sent = WithMappings(teams);
        string message = sent.ToCncnetMessage();

        PlayerExtraOptions received = PlayerExtraOptions.FromMessage(message.Substring(PlayerExtraOptions.CNCNET_MESSAGE_KEY.Length + 1));

        Assert.True(received.IsForceRandomStarts);
        Assert.True(received.IsUseTeamStartMappings);
        Assert.Equal(30, received.TeamStartMappings.Count);

        for (int i = 0; i < 30; i++)
        {
            Assert.Equal(i + 1, received.TeamStartMappings[i].Start);
            Assert.Equal(i, received.TeamStartMappings[i].StartingWaypoint);
            Assert.Equal(teams[i], received.TeamStartMappings[i].Team);
        }

        Assert.Equal("H", received.TeamStartMappings[7].Team);
        Assert.True(received.TeamStartMappings[29].IsBlock);
    }

    [Fact]
    public void MapPresetWithMoreThanEightStartsIsRead()
    {
        // A map's TeamStartMapping preset, as written in its INI.
        List<TeamStartMapping> mappings = TeamStartMapping.FromListString("A,B,C,D,E,F,G,H,A,B,x,-");

        Assert.Equal(12, mappings.Count);
        Assert.Equal(9, mappings[8].Start);
        Assert.Equal("A", mappings[8].Team);
        Assert.Equal("E", mappings[4].Team);
        Assert.True(mappings[10].IsBlock);
        Assert.Equal(10, mappings[10].StartingWaypoint);
    }
}
