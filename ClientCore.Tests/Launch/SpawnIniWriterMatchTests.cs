using System.Collections.Generic;
using System.Linq;

using ClientCore.Launch;
using ClientCore.Launch.Spawner;

using Rampastring.Tools;

using Xunit;

namespace ClientCore.Tests.Launch;

public class SpawnIniWriterMatchTests
{
    private static readonly SpawnIniDialect tiberianSun = SpawnIniDialect.ForClientType(ClientType.TS);
    private static readonly SpawnIniDialect redAlert = SpawnIniDialect.ForClientType(ClientType.RA);
    private static readonly SpawnIniDialect thirtyPlayerYurisRevenge = SpawnIniDialect.ForClientType(ClientType.YR, 30);

    private static readonly int[] colorOrder = [0, 1, 2, 3, 4, 5, 6, 7];

    public static IEnumerable<object[]> GoldenScenarios => MatchScenarios.All.Keys.Select(name => new object[] { name });

    [Theory]
    [MemberData(nameof(GoldenScenarios))]
    public void MatchesGoldenFile(string scenario)
        => GoldenIni.AssertMatches(scenario, SpawnIniWriter.WriteMatch(MatchScenarios.All[scenario](), tiberianSun));

    [Fact]
    public void EveryHumanGetsOneHouseWhenColorsShareAGameColor()
    {
        var request = new MatchLaunchRequest
        {
            LocalPlayerName = "Player",
            Humans = [new HumanHouse { Name = "Player", ColorIndex = 1, StartingWaypoint = 0, TeamId = 1 }],
            AIs = [new AIHouse { InternalSideIndex = 3, ColorIndex = 0, StartingWaypoint = 1, TeamId = 1 }],
            ColorOrder = [0, 1, 1, 2],
        };

        IniFile spawnIni = SpawnIniWriter.WriteMatch(request, tiberianSun);

        // The AI's house is Multi2 in every section.
        Assert.Equal(3, spawnIni.GetIntValue("HouseCountries", "Multi2", -1));
        Assert.Equal(1, spawnIni.GetIntValue("SpawnLocations", "Multi2", -1));
        Assert.Equal(0, spawnIni.GetIntValue("Multi2_Alliances", "HouseAllyOne", -1));
        Assert.False(spawnIni.KeyExists("HouseCountries", "Multi3"));
    }

    [Fact]
    public void HumanWithUnknownColorStillGetsAHouse()
    {
        var request = new MatchLaunchRequest
        {
            LocalPlayerName = "A",
            Humans =
            [
                new HumanHouse { Name = "A", ColorIndex = 99, StartingWaypoint = 0 },
                new HumanHouse { Name = "B", ColorIndex = 2, StartingWaypoint = 1 },
            ],
            ColorOrder = colorOrder,
        };

        IniFile spawnIni = SpawnIniWriter.WriteMatch(request, tiberianSun);

        Assert.Equal(1, spawnIni.GetIntValue("SpawnLocations", "Multi1", -1));
        Assert.Equal(0, spawnIni.GetIntValue("SpawnLocations", "Multi2", -1));
    }

    [Fact]
    public void RedAlertAllianceHouseIdsAreShifted()
    {
        var request = new MatchLaunchRequest
        {
            LocalPlayerName = "Player",
            Humans = [new HumanHouse { Name = "Player", InternalSideIndex = 0, ColorIndex = 0, StartingWaypoint = 0, TeamId = 1 }],
            AIs = [new AIHouse { InternalSideIndex = 1, ColorIndex = 1, StartingWaypoint = 1, TeamId = 1, HandicapLevel = 2 }],
            ColorOrder = colorOrder,
            UIGameMode = "Battle",
            UIMapName = "RA Map",
            CustomLoadScreen = "ls.shp",
        };

        IniFile spawnIni = SpawnIniWriter.WriteMatch(request, redAlert);

        Assert.Equal(13, spawnIni.GetIntValue("Multi1_Alliances", "HouseAllyOne", 0));
        Assert.Equal(12, spawnIni.GetIntValue("Multi2_Alliances", "HouseAllyOne", 0));
    }

    [Fact]
    public void OptionLayersCanTuneTheNetworkButNotTheSession()
    {
        var request = new MatchLaunchRequest
        {
            LocalPlayerName = "Player",
            Humans = [new HumanHouse { Name = "Player" }],
            ColorOrder = colorOrder,
            Network = new MatchNetwork
            {
                FrameSendRate = 7,
                Protocol = 2,
                Session = new TunnelMatchSession { GameID = 4, IsHost = true, Port = 48000, Tunnel = new TunnelEndpoint("127.0.0.1", 50000) },
            },
            OptionLayers =
            [
                MatchScenarios.Layer("GameOptions.ini [ForcedSpawnIniOptions]",
                    ("FrameSendRate", "3"), ("Port", "1"), ("Host", "False"), ("GameID", "0")),
            ],
        };

        IniFile spawnIni = SpawnIniWriter.WriteMatch(request, tiberianSun);

        Assert.Equal("3", spawnIni.GetStringValue("Settings", "FrameSendRate", string.Empty));
        Assert.Equal(48000, spawnIni.GetIntValue("Settings", "Port", 0));
        Assert.True(spawnIni.GetBooleanValue("Settings", "Host", false));
        Assert.Equal(4, spawnIni.GetIntValue("Settings", "GameID", 0));
        Assert.Equal(50000, spawnIni.GetIntValue("Tunnel", "Port", 0));
    }

    [Fact]
    public void RedAlertCoopAlliancesAreShifted()
    {
        IniFile spawnIni = SpawnIniWriter.WriteMatch(MatchScenarios.CoopMapHouses(), redAlert);

        // House IDs are 0-based in the other games and shifted by 12 in Red Alert.
        Assert.Equal(12, spawnIni.GetIntValue("Multi3_Alliances", "HouseAllyOne", -1));
        Assert.Equal(13, spawnIni.GetIntValue("Multi3_Alliances", "HouseAllyTwo", -1));
        Assert.Equal(14, spawnIni.GetIntValue("Multi1_Alliances", "HouseAllyTwo", -1));
        Assert.Equal(16, spawnIni.GetIntValue("Multi4_Alliances", "HouseAllyOne", -1));
        Assert.Equal(15, spawnIni.GetIntValue("Multi5_Alliances", "HouseAllyOne", -1));
    }

    [Fact]
    public void RecordingStates()
    {
        MatchLaunchRequest Request(ReplayRecording? recording) => new()
        {
            LocalPlayerName = "Player",
            Humans = [new HumanHouse { Name = "Player" }],
            ColorOrder = colorOrder,
            Recording = recording,
        };

        IniFile unsupported = SpawnIniWriter.WriteMatch(Request(null), tiberianSun);
        Assert.False(unsupported.KeyExists("Settings", "EnableReplayRecording"));

        IniFile disabled = SpawnIniWriter.WriteMatch(Request(new ReplayRecording { Enabled = false }), tiberianSun);
        Assert.Equal("False", disabled.GetStringValue("Settings", "EnableReplayRecording", string.Empty));
        Assert.False(disabled.KeyExists("Settings", "ReplayFileOut"));
        Assert.False(disabled.SectionExists(SpawnIniWriter.REPLAY_FILE_HASHES));

        IniFile noHashes = SpawnIniWriter.WriteMatch(Request(new ReplayRecording { Enabled = true, FileOut = "r.yrpl" }), tiberianSun);
        Assert.Equal("r.yrpl", noHashes.GetStringValue("Settings", "ReplayFileOut", string.Empty));
        Assert.False(noHashes.SectionExists(SpawnIniWriter.REPLAY_FILE_HASHES));
    }

    [Fact]
    public void NetworkWithoutTunnelOrSession()
    {
        MatchLaunchRequest Request(MatchSession? session) => new()
        {
            LocalPlayerName = "Player",
            Humans = [new HumanHouse { Name = "Player" }],
            ColorOrder = colorOrder,
            Network = new MatchNetwork { FrameSendRate = 7, Protocol = 2, Session = session },
        };

        IniFile noSession = SpawnIniWriter.WriteMatch(Request(null), tiberianSun);
        Assert.Equal(7, noSession.GetIntValue("Settings", "FrameSendRate", 0));
        Assert.False(noSession.KeyExists("Settings", "MaxAhead"));
        Assert.False(noSession.KeyExists("Settings", "GameID"));
        Assert.False(noSession.SectionExists("Tunnel"));

        IniFile noTunnel = SpawnIniWriter.WriteMatch(Request(new TunnelMatchSession { GameID = 4, Port = 48000 }), tiberianSun);
        Assert.False(noTunnel.SectionExists("Tunnel"));
        Assert.Equal(4, noTunnel.GetIntValue("Settings", "GameID", 0));
    }

    /// <summary>
    /// 20 humans and 10 AI players on 8 teams. Humans are given colors in reverse order, so their
    /// MultiN houses follow the color order rather than the order they joined in.
    /// </summary>
    private static MatchLaunchRequest ThirtyPlayers()
    {
        var humans = new List<HumanHouse>();

        for (int i = 0; i < 20; i++)
        {
            humans.Add(new HumanHouse
            {
                Name = "Player" + i,
                InternalSideIndex = i % 3,
                ColorIndex = 29 - i,
                StartingWaypoint = i,
                TeamId = (i % 8) + 1,
                IpAddress = "10.0.0." + (i + 1),
                Port = 48000 - i,
                IsSpectator = i == 19,
            });
        }

        var ais = new List<AIHouse>();

        for (int i = 0; i < 10; i++)
        {
            ais.Add(new AIHouse
            {
                InternalSideIndex = i % 3,
                ColorIndex = i,
                StartingWaypoint = 20 + i,
                TeamId = ((20 + i) % 8) + 1,
                HandicapLevel = i % 3,
            });
        }

        return new MatchLaunchRequest
        {
            LocalPlayerName = "Player0",
            Humans = humans,
            AIs = ais,
            ColorOrder = Enumerable.Range(0, 30).ToList(),
        };
    }

    [Fact]
    public void ThirtyPlayersFillOtherAndMultiSections()
    {
        IniFile spawnIni = SpawnIniWriter.WriteMatch(ThirtyPlayers(), thirtyPlayerYurisRevenge);

        Assert.Equal(20, spawnIni.GetIntValue("Settings", "PlayerCount", 0));
        Assert.Equal(10, spawnIni.GetIntValue("Settings", "AIPlayers", 0));
        Assert.Equal(29, spawnIni.GetIntValue("Settings", "Color", -1));

        // The other humans, in the order they are listed.
        for (int otherId = 1; otherId < 20; otherId++)
        {
            string section = "Other" + otherId;
            Assert.Equal("Player" + otherId, spawnIni.GetStringValue(section, "Name", string.Empty));
            Assert.Equal(29 - otherId, spawnIni.GetIntValue(section, "Color", -1));
            Assert.Equal(48000 - otherId, spawnIni.GetIntValue(section, "Port", 0));
        }

        Assert.False(spawnIni.SectionExists("Other20"));

        // Humans take Multi1..Multi20 in color order, so the last human to join is Multi1.
        for (int multiId = 1; multiId <= 20; multiId++)
        {
            int humanIndex = 20 - multiId;
            Assert.Equal(humanIndex, spawnIni.GetIntValue("SpawnLocations", "Multi" + multiId, -1));
        }

        Assert.True(spawnIni.GetBooleanValue("IsSpectator", "Multi1", false));
        Assert.False(spawnIni.KeyExists("IsSpectator", "Multi2"));

        // AI players follow the humans as Multi21..Multi30.
        for (int aiId = 0; aiId < 10; aiId++)
        {
            string key = "Multi" + (21 + aiId);
            Assert.Equal(aiId, spawnIni.GetIntValue("HouseColors", key, -1));
            Assert.Equal(aiId % 3, spawnIni.GetIntValue("HouseCountries", key, -1));
            Assert.Equal(aiId % 3, spawnIni.GetIntValue("HouseHandicaps", key, -1));
            Assert.Equal(20 + aiId, spawnIni.GetIntValue("SpawnLocations", key, -1));
        }

        Assert.False(spawnIni.KeyExists("HouseColors", "Multi31"));
    }

    [Fact]
    public void ThirtyPlayersUseNumberedAllianceKeys()
    {
        MatchLaunchRequest request = ThirtyPlayers();
        IniFile spawnIni = SpawnIniWriter.WriteMatch(request, thirtyPlayerYurisRevenge);

        // Map every house to its team, by 0-based house ID.
        var teamOfHouse = new Dictionary<int, int>();

        for (int multiId = 1; multiId <= 20; multiId++)
            teamOfHouse[multiId - 1] = request.Humans[20 - multiId].TeamId;

        for (int aiId = 0; aiId < 10; aiId++)
            teamOfHouse[20 + aiId] = request.AIs[aiId].TeamId;

        for (int houseId = 0; houseId < 30; houseId++)
        {
            string section = "Multi" + (houseId + 1) + "_Alliances";
            List<int> expectedAllies = teamOfHouse.Where(kvp => kvp.Value == teamOfHouse[houseId] && kvp.Key != houseId)
                .Select(kvp => kvp.Key).OrderBy(id => id).ToList();

            var allies = new List<int>();

            for (int allyNumber = 1; spawnIni.KeyExists(section, "HouseAlly" + allyNumber); allyNumber++)
                allies.Add(spawnIni.GetIntValue(section, "HouseAlly" + allyNumber, -1));

            Assert.Equal(expectedAllies, allies.OrderBy(id => id).ToList());
            Assert.False(spawnIni.KeyExists(section, "HouseAllyOne"));
        }
    }

    [Fact]
    public void EightPlayersKeepSpelledAllianceKeys()
    {
        var humans = new List<HumanHouse>();

        for (int i = 0; i < 8; i++)
            humans.Add(new HumanHouse { Name = "Player" + i, ColorIndex = i, StartingWaypoint = i, TeamId = 1 });

        var request = new MatchLaunchRequest
        {
            LocalPlayerName = "Player0",
            Humans = humans,
            ColorOrder = colorOrder,
        };

        IniFile spawnIni = SpawnIniWriter.WriteMatch(request, thirtyPlayerYurisRevenge);

        Assert.Equal(1, spawnIni.GetIntValue("Multi1_Alliances", "HouseAllyOne", -1));
        Assert.Equal(7, spawnIni.GetIntValue("Multi1_Alliances", "HouseAllySeven", -1));
        Assert.Equal(6, spawnIni.GetIntValue("Multi8_Alliances", "HouseAllySeven", -1));
        Assert.False(spawnIni.KeyExists("Multi1_Alliances", "HouseAlly1"));
    }

    [Fact]
    public void SpawnersOfEightPlayersOnlyGetSpelledAllianceKeys()
    {
        IniFile spawnIni = SpawnIniWriter.WriteMatch(ThirtyPlayers(), tiberianSun);

        Assert.True(spawnIni.KeyExists("Multi1_Alliances", "HouseAllyOne"));
        Assert.False(spawnIni.KeyExists("Multi1_Alliances", "HouseAlly1"));
    }

    [Fact]
    public void TeamsEToHAreAlliances()
    {
        var request = new MatchLaunchRequest
        {
            LocalPlayerName = "A",
            Humans =
            [
                new HumanHouse { Name = "A", ColorIndex = 0, TeamId = 5 },
                new HumanHouse { Name = "B", ColorIndex = 1, TeamId = 8 },
            ],
            AIs =
            [
                new AIHouse { ColorIndex = 2, TeamId = 5 },
                new AIHouse { ColorIndex = 3, TeamId = 8 },
            ],
            ColorOrder = colorOrder,
        };

        IniFile spawnIni = SpawnIniWriter.WriteMatch(request, tiberianSun);

        Assert.Equal(2, spawnIni.GetIntValue("Multi1_Alliances", "HouseAllyOne", -1));
        Assert.Equal(0, spawnIni.GetIntValue("Multi3_Alliances", "HouseAllyOne", -1));
        Assert.Equal(3, spawnIni.GetIntValue("Multi2_Alliances", "HouseAllyOne", -1));
        Assert.Equal(1, spawnIni.GetIntValue("Multi4_Alliances", "HouseAllyOne", -1));
    }
}
