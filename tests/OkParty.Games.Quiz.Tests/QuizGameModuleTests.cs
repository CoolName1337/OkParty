using System.Text.Json;
using OkParty.Contracts.Games;
using OkParty.Games.Quiz;
using Xunit;

namespace OkParty.Games.Quiz.Tests;

public sealed class QuizGameModuleTests
{
    private readonly QuizGameModule _module = new();
    private static readonly JsonElement Settings = JsonDocument.Parse("""{"questionTimeSeconds":20,"pointsPerQuestion":500,"shuffleQuestions":false}""").RootElement.Clone();
    private static GameContentPackSnapshot Pack() => new(Guid.NewGuid(),"quiz.questions",1,1,"Demo",
        JsonDocument.Parse("""{"questions":[{"prompt":"Какой язык у OkParty?","options":[{"id":"a","text":"C#"},{"id":"b","text":"Ruby"}],"correctOptionId":"a","explanation":"Бэкенд на .NET."},{"prompt":"Сколько будет 2+2?","options":[{"id":"a","text":"4"},{"id":"b","text":"5"}],"correctOptionId":"a"}]}""").RootElement.Clone());

    private GameStartResult Start(DateTimeOffset now) => _module.Start(new GameStartContext("room",
        [new("p1","Игрок 1"),new("p2","Игрок 2")],now,[Pack()]),Settings);

    [Fact]
    public void StartRequiresQuestionPack()
    {
        var result=_module.Start(new GameStartContext("room",[new("p1","A"),new("p2","B")],DateTimeOffset.UtcNow),Settings);
        Assert.False(result.Accepted);
        Assert.Equal("quiz.questions_pack_required",result.ErrorCode);
    }

    [Fact]
    public void CorrectAnswerIsHiddenUntilEveryPlayerHasAnswered()
    {
        var now=DateTimeOffset.UtcNow;
        var started=Start(now);
        Assert.True(started.Accepted);
        using var payload=JsonDocument.Parse("""{"optionId":"a"}""");
        var first=_module.HandleCommand(started.InitialState,new("room","room","p1","c1",1,now.AddSeconds(1)),"quiz.answer",payload.RootElement);
        Assert.True(first.Accepted);
        Assert.Equal("question",first.State.GetProperty("phase").GetString());
        var projection=_module.ProjectState(first.State,new("p2","Player"));
        Assert.False(projection.TryGetProperty("correctOptionId",out _));
        Assert.False(projection.TryGetProperty("answers",out _));
        Assert.Equal("a",_module.ProjectState(first.State,new("p1","Player")).GetProperty("myAnswer").GetString());

        var second=_module.HandleCommand(first.State,new("room","room","p2","c2",2,now.AddSeconds(2)),"quiz.answer",payload.RootElement);
        Assert.True(second.Accepted);
        Assert.Equal("revealed",second.State.GetProperty("phase").GetString());
        Assert.Equal(500,second.State.GetProperty("scores").GetProperty("p1").GetInt32());
        Assert.Equal(500,second.State.GetProperty("scores").GetProperty("p2").GetInt32());
        Assert.Equal("a",_module.ProjectState(second.State,new("__big_screen__","BigScreen")).GetProperty("correctOptionId").GetString());
    }

    [Fact]
    public void PlayerCannotAdvanceQuestionAndHostCan()
    {
        var now=DateTimeOffset.UtcNow;
        var started=Start(now);
        using var payload=JsonDocument.Parse("""{"optionId":"a"}""");
        var one=_module.HandleCommand(started.InitialState,new("room","room","p1","a1",1,now.AddSeconds(1)),"quiz.answer",payload.RootElement);
        var two=_module.HandleCommand(one.State,new("room","room","p2","a2",2,now.AddSeconds(2)),"quiz.answer",payload.RootElement);
        using var empty=JsonDocument.Parse("{}");
        var denied=_module.HandleCommand(two.State,new("room","room","p1","next1",3,now.AddSeconds(3),"Player"),"quiz.host.next",empty.RootElement);
        Assert.False(denied.Accepted);
        var next=_module.HandleCommand(two.State,new("room","room","host","next2",3,now.AddSeconds(3),"Host"),"quiz.host.next",empty.RootElement);
        Assert.True(next.Accepted);
        Assert.Equal(1,next.State.GetProperty("questionIndex").GetInt32());
        Assert.Equal("question",next.State.GetProperty("phase").GetString());
    }
}
