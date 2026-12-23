using System.Text.Json;
using OkParty.Contracts.Games;
using OkParty.Games.Dubbing;
using Xunit;

namespace OkParty.Infrastructure.Tests;

public sealed class DubbingGameModuleTests
{
    private static readonly Guid VideoId = Guid.Parse("d8db47c1-7ec8-4e3a-8cb9-7b84d1dbd131");
    private static readonly GameContentPackSnapshot ScenePack = new(
        Guid.NewGuid(), "dubbing.scenes", 1, 1, "Тестовая сцена",
        JsonDocument.Parse($$"""
        {
          "scene": {
            "id": "scene-1",
            "title": "Тестовая сцена",
            "video": { "mediaAssetId": "{{VideoId}}" },
            "roles": [
              { "id": "role-a", "name": "Персонаж 1" },
              { "id": "role-b", "name": "Персонаж 2" }
            ],
            "lines": [
              { "id": "line-a", "roleId": "role-a", "text": "Первая реплика", "startMs": 0, "endMs": 1200 },
              { "id": "line-b", "roleId": "role-b", "text": "Вторая реплика", "startMs": 1300, "endMs": 2500 }
            ]
          }
        }
        """).RootElement.Clone());

    [Fact]
    public void ValidateSetup_AcceptsParallelByRoleAndRetakeSettings()
    {
        var module = new DubbingGameModule();
        using var settings = JsonDocument.Parse("""{"performanceMode":"parallel","participationMode":"by-role","allowDuplicateRoles":true,"maxRetakes":5}""");

        var result = module.ValidateSetup(
            new GameSetupRequest("studio", 3, false, settings.RootElement),
            Assert.Single(module.GetPresets()));

        Assert.True(result.IsValid);
        Assert.True(Assert.Single(module.GetPresets()).HostParticipatesAsPlayer);
        Assert.Equal("parallel", result.NormalizedSettings.GetProperty("performanceMode").GetString());
        Assert.Equal("by-role", result.NormalizedSettings.GetProperty("participationMode").GetString());
        Assert.False(result.NormalizedSettings.TryGetProperty("allowDuplicateRoles", out _));
        Assert.False(result.NormalizedSettings.TryGetProperty("maxRetakes", out _));
    }

    [Fact]
    public void ByRoleSequentialMode_RoutesEachLineToItsAssignedCharacterOwner()
    {
        var module = new DubbingGameModule();
        using var settings = JsonDocument.Parse("""{"performanceMode":"sequential","participationMode":"by-role","allowDuplicateRoles":false,"maxRetakes":3}""");
        var now = DateTimeOffset.UtcNow;
        var started = module.Start(new GameStartContext("room", [
            new GameParticipant("p1", "Первый"),
            new GameParticipant("p2", "Второй")
        ], now, [ScenePack]), settings.RootElement);
        Assert.True(started.Accepted);

        using var firstRoles = JsonDocument.Parse("""{"roleIds":["role-a"]}""");
        var selectedFirst = module.HandleCommand(started.InitialState,
            new GameCommandContext("room", "session", "p1", "select-a", 1, now),
            "dubbing.roles.select", firstRoles.RootElement);
        Assert.True(selectedFirst.Accepted);

        using var secondRoles = JsonDocument.Parse("""{"roleIds":["role-b"]}""");
        var selectedSecond = module.HandleCommand(selectedFirst.State,
            new GameCommandContext("room", "session", "p2", "select-b", 2, now),
            "dubbing.roles.select", secondRoles.RootElement);
        Assert.True(selectedSecond.Accepted);

        using var empty = JsonDocument.Parse("{}");
        var begun = module.HandleCommand(selectedSecond.State,
            new GameCommandContext("room", "session", "host", "begin", 3, now, "Host"),
            "dubbing.host.begin", empty.RootElement);
        Assert.True(begun.Accepted);
        Assert.Equal(0, begun.State.GetProperty("activeMemberIndex").GetInt32());

        var prematureNext = module.HandleCommand(begun.State,
            new GameCommandContext("room", "session", "host", "next-early", 4, now, "Host"),
            "dubbing.host.next", empty.RootElement);
        Assert.False(prematureNext.Accepted);
        Assert.Equal("dubbing.current_line_not_recorded", prematureNext.ErrorCode);

        using var firstTake = JsonDocument.Parse("{\"mediaAssetId\":\"" + Guid.NewGuid() + "\",\"lineId\":\"line-a\",\"durationMs\":1000}");
        var recordedFirst = module.HandleCommand(begun.State,
            new GameCommandContext("room", "session", "p1", "take-first", 5, now),
            "dubbing.recording.submit", firstTake.RootElement);
        Assert.True(recordedFirst.Accepted);

        var next = module.HandleCommand(recordedFirst.State,
            new GameCommandContext("room", "session", "host", "next", 6, now, "Host"),
            "dubbing.host.next", empty.RootElement);
        Assert.True(next.Accepted);
        Assert.Equal(1, next.State.GetProperty("activeMemberIndex").GetInt32());
        Assert.Equal(1, next.State.GetProperty("activeLineIndex").GetInt32());
    }

    [Fact]
    public void OneParticipantCanSelectMultipleCharacterRoles()
    {
        var module = new DubbingGameModule();
        using var settings = JsonDocument.Parse("""{"performanceMode":"sequential","participationMode":"by-role","allowDuplicateRoles":false,"maxRetakes":3}""");
        var now = DateTimeOffset.UtcNow;
        var started = module.Start(new GameStartContext("room", [
            new GameParticipant("p1", "Актёр"),
            new GameParticipant("p2", "Второй участник")
        ], now, [ScenePack]), settings.RootElement);
        using var bothRoles = JsonDocument.Parse("""{"roleIds":["role-a","role-b"]}""");

        var selected = module.HandleCommand(started.InitialState,
            new GameCommandContext("room", "session", "p1", "select-both", 1, now),
            "dubbing.roles.select", bothRoles.RootElement);

        Assert.True(selected.Accepted);
        Assert.Equal(2, selected.State.GetProperty("members")[0].GetProperty("roleIds").GetArrayLength());
    }

    [Fact]
    public void RoleSelectionRequiresEverySpeakingCharacterToHaveAnActor()
    {
        var module = new DubbingGameModule();
        using var settings = JsonDocument.Parse("""{"performanceMode":"sequential","participationMode":"by-role","allowDuplicateRoles":false,"maxRetakes":3}""");
        var now = DateTimeOffset.UtcNow;
        var started = module.Start(new GameStartContext("room", [
            new GameParticipant("p1", "Актёр")
        ], now, [ScenePack]), settings.RootElement);
        using var onlyFirstRole = JsonDocument.Parse("""{"roleIds":["role-a"]}""");
        var selected = module.HandleCommand(started.InitialState,
            new GameCommandContext("room", "session", "p1", "select-a", 1, now),
            "dubbing.roles.select", onlyFirstRole.RootElement);
        using var empty = JsonDocument.Parse("{}");

        var begin = module.HandleCommand(selected.State,
            new GameCommandContext("room", "session", "host", "begin", 2, now, "Host"),
            "dubbing.host.begin", empty.RootElement);

        Assert.False(begin.Accepted);
        Assert.Equal("dubbing.roles_not_assigned", begin.ErrorCode);
    }

    [Fact]
    public void ByLineStartsImmediatelyAndOnlyOnePlayerCanClaimALine()
    {
        var module = new DubbingGameModule();
        using var settings = JsonDocument.Parse("""{"performanceMode":"parallel","participationMode":"by-line"}""");
        var now = DateTimeOffset.UtcNow;
        var started = module.Start(new GameStartContext("room", [
            new GameParticipant("p1", "Первый"),
            new GameParticipant("p2", "Второй")
        ], now, [ScenePack]), settings.RootElement);
        Assert.Equal("recording", started.InitialState.GetProperty("phase").GetString());

        using var claim = JsonDocument.Parse("""{"lineId":"line-a"}""");
        var first = module.HandleCommand(started.InitialState,
            new GameCommandContext("room", "session", "p1", "claim-a", 1, now),
            "dubbing.line.claim", claim.RootElement);
        var second = module.HandleCommand(first.State,
            new GameCommandContext("room", "session", "p2", "claim-a", 2, now),
            "dubbing.line.claim", claim.RootElement);

        Assert.True(first.Accepted);
        Assert.False(second.Accepted);
        Assert.Equal("dubbing.line_already_claimed", second.ErrorCode);
    }

    [Fact]
    public void ByLineRecordingCanBeDeletedOnlyByItsOwner()
    {
        var module = new DubbingGameModule();
        using var settings = JsonDocument.Parse("""{"performanceMode":"parallel","participationMode":"by-line"}""");
        var now = DateTimeOffset.UtcNow;
        var started = module.Start(new GameStartContext("room", [
            new GameParticipant("p1", "Первый"),
            new GameParticipant("p2", "Второй")
        ], now, [ScenePack]), settings.RootElement);
        using var claim = JsonDocument.Parse("""{"lineId":"line-a"}""");
        var claimed = module.HandleCommand(started.InitialState,
            new GameCommandContext("room", "session", "p1", "claim-a", 1, now),
            "dubbing.line.claim", claim.RootElement);
        using var take = JsonDocument.Parse("{\"mediaAssetId\":\"" + Guid.NewGuid() + "\",\"lineId\":\"line-a\",\"durationMs\":1000}");
        var recorded = module.HandleCommand(claimed.State,
            new GameCommandContext("room", "session", "p1", "take-a", 2, now),
            "dubbing.recording.submit", take.RootElement);
        var strangerDelete = module.HandleCommand(recorded.State,
            new GameCommandContext("room", "session", "p2", "delete-a", 3, now),
            "dubbing.recording.delete", claim.RootElement);
        var ownerDelete = module.HandleCommand(recorded.State,
            new GameCommandContext("room", "session", "p1", "delete-a", 4, now),
            "dubbing.recording.delete", claim.RootElement);

        Assert.True(recorded.Accepted);
        Assert.False(strangerDelete.Accepted);
        Assert.True(ownerDelete.Accepted);
        Assert.Empty(ownerDelete.State.GetProperty("members")[0].GetProperty("recordings").EnumerateArray());
    }

    [Fact]
    public void SceneContent_AcceptsSeparateDialogueAndBackgroundStems()
    {
        var contentType = new DubbingScenesContentType();
        using var payload = JsonDocument.Parse($$"""
        {
          "scene": {
            "id": "scene-1",
            "title": "Сцена со звуком",
            "video": { "mediaAssetId": "{{VideoId}}" },
            "audio": {
              "background": { "mediaAssetId": "9f876e4b-0e3d-4a4e-88d9-69c2cc7a7e35" },
              "dialogue": { "mediaAssetId": "e71b1d95-3a62-44a5-a130-2f80cdbff9c1" },
              "backgroundVolume": 0.75
            },
            "roles": [{ "id": "role-a", "name": "Персонаж 1" }],
            "lines": [{ "id": "line-a", "roleId": "role-a", "text": "Тест", "startMs": 0, "endMs": 1000 }]
          }
        }
        """);

        var result = contentType.Validate(payload.RootElement, 1);

        Assert.True(result.IsValid);
    }

    [Fact]
    public void RoleSelectionCanBeUpdatedImmediatelyAndCleared()
    {
        var module = new DubbingGameModule();
        using var settings = JsonDocument.Parse("""{"performanceMode":"parallel","participationMode":"by-role"}""");
        var now = DateTimeOffset.UtcNow;
        var started = module.Start(new GameStartContext("room", [
            new GameParticipant("p1", "Первый"),
            new GameParticipant("p2", "Второй")
        ], now, [ScenePack]), settings.RootElement);

        using var select = JsonDocument.Parse("""{"roleIds":["role-a"]}""");
        var selected = module.HandleCommand(started.InitialState,
            new GameCommandContext("room", "session", "p1", "select", 1, now),
            "dubbing.roles.select", select.RootElement);
        Assert.True(selected.Accepted);

        using var clear = JsonDocument.Parse("""{"roleIds":[]}""");
        var cleared = module.HandleCommand(selected.State,
            new GameCommandContext("room", "session", "p1", "clear", 2, now),
            "dubbing.roles.select", clear.RootElement);

        Assert.True(cleared.Accepted);
        Assert.Empty(cleared.State.GetProperty("members")[0].GetProperty("roleIds").EnumerateArray());
    }

    [Fact]
    public void BigScreenHostCanFinishOnlyAfterEveryLineHasARecording()
    {
        var module = new DubbingGameModule();
        using var settings = JsonDocument.Parse("""{"performanceMode":"sequential","participationMode":"by-role"}""");
        using var empty = JsonDocument.Parse("{}");
        var now = DateTimeOffset.UtcNow;
        var started = module.Start(new GameStartContext("room", [
            new GameParticipant("p1", "Первый"),
            new GameParticipant("p2", "Второй")
        ], now, [ScenePack]), settings.RootElement);

        using var roleA = JsonDocument.Parse("""{"roleIds":["role-a"]}""");
        using var roleB = JsonDocument.Parse("""{"roleIds":["role-b"]}""");
        var selectedA = module.HandleCommand(started.InitialState,
            new GameCommandContext("room", "session", "p1", "role-a", 1, now),
            "dubbing.roles.select", roleA.RootElement);
        var selectedB = module.HandleCommand(selectedA.State,
            new GameCommandContext("room", "session", "p2", "role-b", 2, now),
            "dubbing.roles.select", roleB.RootElement);

        var begun = module.HandleCommand(selectedB.State,
            new GameCommandContext("room", "session", "host", "begin", 3, now, "HostBigScreen"),
            "dubbing.host.begin", empty.RootElement);
        Assert.True(begun.Accepted);

        var prematureFinish = module.HandleCommand(begun.State,
            new GameCommandContext("room", "session", "host", "finish-early", 4, now, "HostBigScreen"),
            "dubbing.host.finish", empty.RootElement);
        Assert.False(prematureFinish.Accepted);
        Assert.Equal("dubbing.lines_not_completed", prematureFinish.ErrorCode);

        using var takeA = JsonDocument.Parse($$"""{"mediaAssetId":"{{Guid.NewGuid()}}","lineId":"line-a","durationMs":1000}""");
        var recordedA = module.HandleCommand(begun.State,
            new GameCommandContext("room", "session", "p1", "take-a", 4, now),
            "dubbing.recording.submit", takeA.RootElement);
        Assert.True(recordedA.Accepted);

        var advanced = module.HandleCommand(recordedA.State,
            new GameCommandContext("room", "session", "host", "next", 5, now, "HostBigScreen"),
            "dubbing.host.next", empty.RootElement);
        Assert.True(advanced.Accepted);

        using var takeB = JsonDocument.Parse($$"""{"mediaAssetId":"{{Guid.NewGuid()}}","lineId":"line-b","durationMs":1000}""");
        var recordedB = module.HandleCommand(advanced.State,
            new GameCommandContext("room", "session", "p2", "take-b", 6, now),
            "dubbing.recording.submit", takeB.RootElement);
        Assert.True(recordedB.Accepted);

        var finished = module.HandleCommand(recordedB.State,
            new GameCommandContext("room", "session", "host", "finish", 7, now, "HostBigScreen"),
            "dubbing.host.finish", empty.RootElement);

        Assert.True(finished.Accepted);
        Assert.Equal("completed", finished.State.GetProperty("phase").GetString());
    }
}
