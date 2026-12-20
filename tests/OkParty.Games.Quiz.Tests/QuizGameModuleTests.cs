using System.Text.Json;
using OkParty.Contracts.Games;
using OkParty.Games.Quiz;
using Xunit;

namespace OkParty.Games.Quiz.Tests;

public sealed class QuizGameModuleTests
{
    private readonly QuizGameModule _module = new();
    private static readonly JsonElement Settings = JsonDocument.Parse("""{"questionTimeSeconds":20,"pointsPerQuestion":500,"shuffleQuestions":false,"speedBonusEnabled":false,"streakBonusEnabled":false}""").RootElement.Clone();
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
        Assert.Equal("a",_module.ProjectState(first.State,new("p1","Player")).GetProperty("myAnswer")[0].GetString());

        var second=_module.HandleCommand(first.State,new("room","room","p2","c2",2,now.AddSeconds(2)),"quiz.answer",payload.RootElement);
        Assert.True(second.Accepted);
        Assert.Equal("revealed",second.State.GetProperty("phase").GetString());
        Assert.Equal(500,second.State.GetProperty("scores").GetProperty("p1").GetInt32());
        Assert.Equal(500,second.State.GetProperty("scores").GetProperty("p2").GetInt32());
        var revealedProjection=_module.ProjectState(second.State,new("__big_screen__","BigScreen"));
        Assert.Equal("a",revealedProjection.GetProperty("correctOptionId").GetString());
        Assert.Equal(1000L,revealedProjection.GetProperty("answerTimesMilliseconds").GetProperty("p1").GetInt64());
        Assert.Equal(2000L,revealedProjection.GetProperty("answerTimesMilliseconds").GetProperty("p2").GetInt64());
    }

    [Fact]
    public void MultipleCorrectOptionsRequireAnExactSetMatch()
    {
        var pack = new GameContentPackSnapshot(Guid.NewGuid(),"quiz.questions",1,3,"Multi",
            JsonDocument.Parse("""{"questions":[{"prompt":"Выбери все верные варианты","answerMode":"multiple","options":[{"id":"a","text":"A"},{"id":"b","text":"B"},{"id":"c","text":"C"}],"correctOptionIds":["a","c"]}]}""").RootElement.Clone());
        var now=DateTimeOffset.UtcNow;
        var started=_module.Start(new GameStartContext("room",[new("p1","A"),new("p2","B")],now,[pack]),Settings);
        Assert.True(started.Accepted);
        using var both=JsonDocument.Parse("""{"optionIds":["c","a"]}""");
        using var one=JsonDocument.Parse("""{"optionIds":["a"]}""");
        var first=_module.HandleCommand(started.InitialState,new("room","room","p1","m1",1,now.AddSeconds(1)),"quiz.answer",both.RootElement);
        Assert.True(first.Accepted);
        var second=_module.HandleCommand(first.State,new("room","room","p2","m2",2,now.AddSeconds(2)),"quiz.answer",one.RootElement);
        Assert.True(second.Accepted);
        Assert.Equal(500,second.State.GetProperty("scores").GetProperty("p1").GetInt32());
        Assert.Equal(0,second.State.GetProperty("scores").GetProperty("p2").GetInt32());
        var projection=_module.ProjectState(second.State,new("p1","Player"));
        Assert.Equal(2,projection.GetProperty("correctOptionIds").GetArrayLength());
        Assert.Equal(2,projection.GetProperty("myAnswer").GetArrayLength());
    }

    [Fact]
    public void SpeedAndStreakBonusesAreCalculatedFromServerReceivedTime()
    {
        var settings=JsonDocument.Parse("""{"questionTimeSeconds":20,"pointsPerQuestion":500,"shuffleQuestions":false,"speedBonusEnabled":true,"speedBonusMaxPoints":500,"streakBonusEnabled":true,"streakBonusEvery":2,"streakBonusPoints":200,"hostConfirmsNextQuestion":true}""").RootElement.Clone();
        var now=DateTimeOffset.UtcNow;
        var started=_module.Start(new GameStartContext("room",[new("p1","A"),new("p2","B")],now,[Pack()]),settings);
        using var correct=JsonDocument.Parse("""{"optionId":"a"}""");
        using var wrong=JsonDocument.Parse("""{"optionId":"b"}""");
        var p1=_module.HandleCommand(started.InitialState,new("room","room","p1","s1",1,now.AddSeconds(1)),"quiz.answer",correct.RootElement);
        var reveal=_module.HandleCommand(p1.State,new("room","room","p2","s2",2,now.AddSeconds(2)),"quiz.answer",wrong.RootElement);
        Assert.Equal(975,reveal.State.GetProperty("scores").GetProperty("p1").GetInt32());
        Assert.Equal(475,reveal.State.GetProperty("speedBonusEarned").GetProperty("p1").GetInt32());
        Assert.Equal(1,reveal.State.GetProperty("currentStreaks").GetProperty("p1").GetInt32());

        var next=_module.HandleCommand(reveal.State,new("room","room","host","n1",3,now.AddSeconds(3),"Host"),"quiz.host.next",JsonDocument.Parse("{}").RootElement);
        var p1Second=_module.HandleCommand(next.State,new("room","room","p1","s3",4,now.AddSeconds(5)),"quiz.answer",correct.RootElement);
        var p2Second=_module.HandleCommand(p1Second.State,new("room","room","p2","s4",5,now.AddSeconds(6)),"quiz.answer",correct.RootElement);
        Assert.Equal(2125,p2Second.State.GetProperty("scores").GetProperty("p1").GetInt32());
        Assert.Equal(200,p2Second.State.GetProperty("streakBonusEarned").GetProperty("p1").GetInt32());
        Assert.Equal(2,p2Second.State.GetProperty("bestStreaks").GetProperty("p1").GetInt32());
    }

    [Fact]
    public void AutomaticProgressionWaitsForConfiguredDelayAndUsesSystemCommand()
    {
        var settings=JsonDocument.Parse("""{"questionTimeSeconds":20,"pointsPerQuestion":500,"shuffleQuestions":false,"speedBonusEnabled":false,"streakBonusEnabled":false,"hostConfirmsNextQuestion":false,"nextQuestionDelaySeconds":5}""").RootElement.Clone();
        var now=DateTimeOffset.UtcNow;
        var started=_module.Start(new GameStartContext("room",[new("p1","A"),new("p2","B")],now,[Pack()]),settings);
        using var correct=JsonDocument.Parse("""{"optionId":"a"}""");
        var first=_module.HandleCommand(started.InitialState,new("room","room","p1","a1",1,now.AddSeconds(1)),"quiz.answer",correct.RootElement);
        var reveal=_module.HandleCommand(first.State,new("room","room","p2","a2",2,now.AddSeconds(2)),"quiz.answer",correct.RootElement);
        var scheduled=_module.GetNextScheduledAction(reveal.State);
        Assert.Equal("quiz.auto.next",scheduled!.CommandType);
        Assert.Equal(now.AddSeconds(7),scheduled.DueAt);
        var early=_module.HandleCommand(reveal.State,new("room","room","__system__","auto1",3,now.AddSeconds(6)),"quiz.auto.next",JsonDocument.Parse("{}").RootElement);
        Assert.False(early.Accepted);
        var due=_module.HandleCommand(reveal.State,new("room","room","__system__","auto2",3,now.AddSeconds(7)),"quiz.auto.next",JsonDocument.Parse("{}").RootElement);
        Assert.True(due.Accepted);
        Assert.Equal(1,due.State.GetProperty("questionIndex").GetInt32());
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
