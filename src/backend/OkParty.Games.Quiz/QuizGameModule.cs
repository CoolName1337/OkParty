using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using OkParty.Contracts.Games;

namespace OkParty.Games.Quiz;

/// <summary>Server-authoritative quiz. Timing, scoring, streaks and progression are decided only by the server.</summary>
public sealed class QuizGameModule : IGameModule, IGameDefinition, IGamePresetProvider
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly JsonElement Defaults = JsonDocument.Parse("""
    {
      "questionTimeSeconds":20,"pointsPerQuestion":1000,"shuffleQuestions":true,
      "speedBonusEnabled":true,"speedBonusMaxPoints":500,
      "streakBonusEnabled":true,"streakBonusEvery":3,"streakBonusPoints":250,
      "hostConfirmsNextQuestion":true,"nextQuestionDelaySeconds":5
    }
    """).RootElement.Clone();
    private static readonly JsonElement Schema = JsonDocument.Parse("""
    {"type":"object","additionalProperties":false,"properties":{
      "questionTimeSeconds":{"type":"integer","minimum":10,"maximum":180},
      "pointsPerQuestion":{"type":"integer","minimum":100,"maximum":10000},
      "shuffleQuestions":{"type":"boolean"},
      "speedBonusEnabled":{"type":"boolean"},
      "speedBonusMaxPoints":{"type":"integer","minimum":0,"maximum":5000},
      "streakBonusEnabled":{"type":"boolean"},
      "streakBonusEvery":{"type":"integer","minimum":2,"maximum":10},
      "streakBonusPoints":{"type":"integer","minimum":0,"maximum":5000},
      "hostConfirmsNextQuestion":{"type":"boolean"},
      "nextQuestionDelaySeconds":{"type":"integer","minimum":1,"maximum":30}
    }}
    """).RootElement.Clone();

    public string GameId => "quiz";
    string IGamePresetProvider.GameId => GameId;
    public int ContractVersion => 2;
    public GameDefinitionDescriptor Definition { get; } = new(
        "quiz", 2, "Квиз", "Отвечайте на вопросы, собирайте серии и зарабатывайте бонусы за скорость.",
        2, 24, GameCapability.HostMayPlay | GameCapability.CustomSettings | GameCapability.ContentPacks,
        Array.Empty<GameRoleDefinition>(), new[] { "quiz.questions" });

    // The platform currently expects a launch profile. Quiz exposes exactly one neutral profile;
    // all player-facing configuration lives in the game's rules document.
    public IReadOnlyList<GamePresetDefinition> GetPresets() =>
    [
        new("default", "Квиз", "Правила настраиваются в комнате.", 2, 24, true, false, Defaults, Schema)
    ];

    public GameSetupValidation ValidateSetup(GameSetupRequest request, GamePresetDefinition preset)
    {
        if (request.PlayerCount is < 2 or > 24) return GameSetupValidation.Reject("quiz.player_count_out_of_range");
        if (request.AllowSpectators) return GameSetupValidation.Reject("game.spectators_not_supported");
        var overrides = request.Settings.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
            ? JsonDocument.Parse("{}").RootElement.Clone() : request.Settings.Clone();
        if (overrides.ValueKind != JsonValueKind.Object) return GameSetupValidation.Reject("game.settings_must_be_object");
        var allowed = new HashSet<string>([
            "questionTimeSeconds","pointsPerQuestion","shuffleQuestions","speedBonusEnabled","speedBonusMaxPoints",
            "streakBonusEnabled","streakBonusEvery","streakBonusPoints","hostConfirmsNextQuestion","nextQuestionDelaySeconds"
        ], StringComparer.Ordinal);
        foreach (var property in overrides.EnumerateObject())
            if (!allowed.Contains(property.Name)) return GameSetupValidation.Reject("game.settings_unknown_property");
        var merged = JsonNode.Parse(Defaults.GetRawText())!.AsObject();
        foreach (var property in overrides.EnumerateObject()) merged[property.Name] = JsonNode.Parse(property.Value.GetRawText());
        var normalized = JsonSerializer.SerializeToElement(merged);
        if (!Integer(normalized,"questionTimeSeconds",10,180) ||
            !Integer(normalized,"pointsPerQuestion",100,10000) ||
            !Boolean(normalized,"shuffleQuestions") ||
            !Boolean(normalized,"speedBonusEnabled") ||
            !Integer(normalized,"speedBonusMaxPoints",0,5000) ||
            !Boolean(normalized,"streakBonusEnabled") ||
            !Integer(normalized,"streakBonusEvery",2,10) ||
            !Integer(normalized,"streakBonusPoints",0,5000) ||
            !Boolean(normalized,"hostConfirmsNextQuestion") ||
            !Integer(normalized,"nextQuestionDelaySeconds",1,30))
            return GameSetupValidation.Reject("quiz.settings_out_of_range");
        return GameSetupValidation.Accept(preset, normalized);
    }

    public GameStartResult Start(GameStartContext context, JsonElement settings)
    {
        if (context.Participants.Count is < 2 or > 24) return RejectStart("quiz.requires_two_to_twenty_four_players");
        var packs = context.ContentPacks?.Where(x => x.ContentTypeId == "quiz.questions").ToArray() ?? [];
        if (packs.Length == 0) return RejectStart("quiz.questions_pack_required");
        var questions = packs.SelectMany(ReadQuestions).ToList();
        if (questions.Count == 0) return RejectStart("quiz.questions_empty");
        if (ReadBool(settings,"shuffleQuestions",true)) Shuffle(questions);
        var duration = ReadInt(settings,"questionTimeSeconds",20);
        var players = context.Participants.Select(x => new QuizPlayer(x.MemberId,x.DisplayName)).ToArray();
        var state = new QuizState(
            "question",1,0,questions.ToArray(),players,
            players.ToDictionary(x=>x.MemberId,_=>0,StringComparer.Ordinal),
            players.ToDictionary(x=>x.MemberId,_=>0,StringComparer.Ordinal),
            players.ToDictionary(x=>x.MemberId,_=>0,StringComparer.Ordinal),
            new Dictionary<string,QuizAnswer>(StringComparer.Ordinal),
            context.StartedAt,context.StartedAt.AddSeconds(duration),duration,
            ReadInt(settings,"pointsPerQuestion",1000),
            ReadBool(settings,"speedBonusEnabled",true),ReadInt(settings,"speedBonusMaxPoints",500),
            ReadBool(settings,"streakBonusEnabled",true),ReadInt(settings,"streakBonusEvery",3),ReadInt(settings,"streakBonusPoints",250),
            ReadBool(settings,"hostConfirmsNextQuestion",true),ReadInt(settings,"nextQuestionDelaySeconds",5),null,false);
        return new(true,null,JsonSerializer.SerializeToElement(state,JsonOptions),
            [new GameEvent("quiz.started",JsonSerializer.SerializeToElement(new { questionCount=questions.Count,playerCount=players.Length }))]);
    }

    public GameCommandResult HandleCommand(JsonElement state,GameCommandContext context,string commandType,JsonElement payload)
    {
        var current=state.Deserialize<QuizState>(JsonOptions);
        if(current is null)return Reject(state,"quiz.invalid_state");
        if(current.Phase=="completed")return Reject(state,"quiz.completed");

        if(commandType=="quiz.timeout")
        {
            if(context.MemberId!="__system__")return Reject(state,"platform.system_command_only");
            if(current.Phase!="question"||current.QuestionEndsAt is null||context.ReceivedAt<current.QuestionEndsAt)return Reject(state,"quiz.question_not_expired");
            return Reveal(current,context.ReceivedAt,true);
        }
        if(commandType=="quiz.auto.next")
        {
            if(context.MemberId!="__system__")return Reject(state,"platform.system_command_only");
            if(current.HostConfirmsNextQuestion||current.Phase!="revealed"||current.TransitionDueAt is null||context.ReceivedAt<current.TransitionDueAt)
                return Reject(state,"quiz.auto_transition_not_due");
            return Advance(current,context.ReceivedAt);
        }
        if(commandType=="quiz.host.next")
        {
            if(context.Role!="Host")return Reject(state,"platform.host_only");
            if(current.Phase!="revealed")return Reject(state,"quiz.question_not_revealed");
            return Advance(current,context.ReceivedAt);
        }
        if(commandType!="quiz.answer")return Reject(state,"platform.unknown_command");
        if(current.Phase!="question")return Reject(state,"quiz.answers_closed");
        if(current.QuestionEndsAt is null||context.ReceivedAt>=current.QuestionEndsAt)return Reject(state,"quiz.question_expired");
        if(!current.Players.Any(x=>x.MemberId==context.MemberId))return Reject(state,"platform.not_a_participant");
        if(current.Answers.ContainsKey(context.MemberId))return Reject(state,"quiz.already_answered");
        var question=current.Questions[current.QuestionIndex];
        string[] optionIds;
        if(payload.TryGetProperty("optionIds",out var optionValues)&&optionValues.ValueKind==JsonValueKind.Array)
            optionIds=optionValues.EnumerateArray().Where(x=>x.ValueKind==JsonValueKind.String).Select(x=>x.GetString()!).Distinct(StringComparer.Ordinal).ToArray();
        else if(payload.TryGetProperty("optionId",out var optionValue)&&optionValue.ValueKind==JsonValueKind.String)
            optionIds=[optionValue.GetString()!];
        else return Reject(state,"quiz.option_required");
        if(optionIds.Length==0||optionIds.Length>question.Options.Length||
            (question.AnswerMode=="single"&&optionIds.Length!=1)||
            optionIds.Any(id=>!question.Options.Any(x=>x.Id==id)))return Reject(state,"quiz.option_invalid");
        var elapsed=Math.Clamp((long)(context.ReceivedAt-current.QuestionStartedAt).TotalMilliseconds,0,(long)current.QuestionTimeSeconds*1000);
        var answers=new Dictionary<string,QuizAnswer>(current.Answers,StringComparer.Ordinal)
        { [context.MemberId]=new QuizAnswer(optionIds,context.ReceivedAt,elapsed) };
        var updated=current with{Answers=answers};
        if(answers.Count==current.Players.Length)return Reveal(updated,context.ReceivedAt,false);
        return Accepted(updated,"quiz.answer_received",new{answeredCount=answers.Count,playerCount=current.Players.Length});
    }

    private static GameCommandResult Reveal(QuizState current,DateTimeOffset now,bool timedOut)
    {
        var question=current.Questions[current.QuestionIndex];
        var scores=new Dictionary<string,int>(current.Scores,StringComparer.Ordinal);
        var streaks=new Dictionary<string,int>(current.CurrentStreaks,StringComparer.Ordinal);
        var best=new Dictionary<string,int>(current.BestStreaks,StringComparer.Ordinal);
        var pointsEarned=new Dictionary<string,int>(StringComparer.Ordinal);
        var speedEarned=new Dictionary<string,int>(StringComparer.Ordinal);
        var streakEarned=new Dictionary<string,int>(StringComparer.Ordinal);
        foreach(var player in current.Players)
        {
            if(!current.Answers.TryGetValue(player.MemberId,out var answer)||!answer.OptionIds.OrderBy(x=>x,StringComparer.Ordinal).SequenceEqual(question.CorrectOptionIds.OrderBy(x=>x,StringComparer.Ordinal),StringComparer.Ordinal))
            { streaks[player.MemberId]=0;pointsEarned[player.MemberId]=0;speedEarned[player.MemberId]=0;streakEarned[player.MemberId]=0;continue; }
            var streak=streaks.GetValueOrDefault(player.MemberId)+1;
            streaks[player.MemberId]=streak;
            best[player.MemberId]=Math.Max(best.GetValueOrDefault(player.MemberId),streak);
            var speed=current.SpeedBonusEnabled
                ? (int)Math.Round(current.SpeedBonusMaxPoints*Math.Clamp(1d-(double)answer.ElapsedMilliseconds/(current.QuestionTimeSeconds*1000d),0d,1d),MidpointRounding.AwayFromZero)
                : 0;
            var streakBonus=current.StreakBonusEnabled&&streak%current.StreakBonusEvery==0?current.StreakBonusPoints:0;
            var earned=current.PointsPerQuestion+speed+streakBonus;
            scores[player.MemberId]=scores.GetValueOrDefault(player.MemberId)+earned;
            pointsEarned[player.MemberId]=earned;speedEarned[player.MemberId]=speed;streakEarned[player.MemberId]=streakBonus;
        }
        DateTimeOffset? transitionDue=current.HostConfirmsNextQuestion?null:now.AddSeconds(current.NextQuestionDelaySeconds);
        var revealed=current with{Phase="revealed",Scores=scores,CurrentStreaks=streaks,BestStreaks=best,
            QuestionEndsAt=null,TransitionDueAt=transitionDue,TimedOut=timedOut,
            PointsEarned=pointsEarned,SpeedBonusEarned=speedEarned,StreakBonusEarned=streakEarned};
        return Accepted(revealed,"quiz.answer_revealed",new{
            correctOptionId=question.CorrectOptionIds[0],correctOptionIds=question.CorrectOptionIds,explanation=question.Explanation,
            answeredCount=current.Answers.Count,playerCount=current.Players.Length,
            pointsEarned,speedBonusEarned=speedEarned,streakBonusEarned=streakEarned,currentStreaks=streaks
        });
    }

    private static GameCommandResult Advance(QuizState current,DateTimeOffset now)
    {
        var nextIndex=current.QuestionIndex+1;
        if(nextIndex>=current.Questions.Length)
            return Accepted(current with{Phase="completed",QuestionEndsAt=null,TransitionDueAt=null},"quiz.completed",new{});
        var duration=current.QuestionTimeSeconds;
        var next=current with{Phase="question",QuestionIndex=nextIndex,Answers=new Dictionary<string,QuizAnswer>(StringComparer.Ordinal),
            QuestionStartedAt=now,QuestionEndsAt=now.AddSeconds(duration),TransitionDueAt=null,
            PointsEarned=new Dictionary<string,int>(StringComparer.Ordinal),SpeedBonusEarned=new Dictionary<string,int>(StringComparer.Ordinal),
            StreakBonusEarned=new Dictionary<string,int>(StringComparer.Ordinal),TimedOut=false};
        return Accepted(next,"quiz.question_started",new{questionNumber=nextIndex+1});
    }

    public JsonElement ProjectState(JsonElement state,GameViewer viewer)
    {
        var current=state.Deserialize<QuizState>(JsonOptions);
        if(current is null)return state.Clone();
        var projected=JsonNode.Parse(state.GetRawText())!.AsObject();
        projected.Remove("questions");projected.Remove("answers");
        projected["questionCount"]=current.Questions.Length;
        projected["answeredCount"]=current.Answers.Count;
        projected["question"]=JsonSerializer.SerializeToNode(new{current.Questions[current.QuestionIndex].Prompt,options=current.Questions[current.QuestionIndex].Options,answerMode=current.Questions[current.QuestionIndex].AnswerMode,media=current.Questions[current.QuestionIndex].Media},JsonOptions);
        if(current.Phase=="revealed")
        {
            projected["correctOptionId"]=current.Questions[current.QuestionIndex].CorrectOptionIds[0];
            projected["correctOptionIds"]=JsonSerializer.SerializeToNode(current.Questions[current.QuestionIndex].CorrectOptionIds,JsonOptions);
            projected["explanation"]=current.Questions[current.QuestionIndex].Explanation;
            projected["answerTimesMilliseconds"]=JsonSerializer.SerializeToNode(current.Answers.ToDictionary(x=>x.Key,x=>x.Value.ElapsedMilliseconds,StringComparer.Ordinal),JsonOptions);
        }
        else{projected.Remove("correctOptionId");projected.Remove("correctOptionIds");projected.Remove("explanation");projected.Remove("answerTimesMilliseconds");}
        projected["myAnswer"]=current.Answers.TryGetValue(viewer.MemberId,out var answer)?JsonSerializer.SerializeToNode(answer.OptionIds,JsonOptions):null;
        projected["myAnswerElapsedMilliseconds"]=current.Answers.TryGetValue(viewer.MemberId,out answer)?answer.ElapsedMilliseconds:null;
        projected["myPointsEarned"]=current.PointsEarned?.GetValueOrDefault(viewer.MemberId) ?? 0;
        projected["mySpeedBonusEarned"]=current.SpeedBonusEarned?.GetValueOrDefault(viewer.MemberId) ?? 0;
        projected["myStreakBonusEarned"]=current.StreakBonusEarned?.GetValueOrDefault(viewer.MemberId) ?? 0;
        projected["currentStreaks"]=JsonSerializer.SerializeToNode(current.CurrentStreaks,JsonOptions);
        projected["bestStreaks"]=JsonSerializer.SerializeToNode(current.BestStreaks,JsonOptions);
        return JsonSerializer.SerializeToElement(projected,JsonOptions);
    }

    public GameScheduledAction? GetNextScheduledAction(JsonElement state)
    {
        var current=state.Deserialize<QuizState>(JsonOptions);
        if(current?.Phase=="question"&&current.QuestionEndsAt is not null)
            return new($"question:{current.QuestionIndex}",current.QuestionEndsAt.Value,"quiz.timeout",JsonSerializer.SerializeToElement(new{}));
        if(current?.Phase=="revealed"&&!current.HostConfirmsNextQuestion&&current.TransitionDueAt is not null)
            return new($"next:{current.QuestionIndex}",current.TransitionDueAt.Value,"quiz.auto.next",JsonSerializer.SerializeToElement(new{}));
        return null;
    }

    private static IEnumerable<QuizQuestion> ReadQuestions(GameContentPackSnapshot pack)
    {
        if(pack.Payload is not{ValueKind:JsonValueKind.Object} payload||!payload.TryGetProperty("questions",out var questions)||questions.ValueKind!=JsonValueKind.Array)yield break;
        foreach(var item in questions.EnumerateArray())
        {
            if(!item.TryGetProperty("prompt",out var prompt)||prompt.ValueKind!=JsonValueKind.String||
               !item.TryGetProperty("options",out var options)||options.ValueKind!=JsonValueKind.Array)continue;
            var parsed=options.EnumerateArray().Where(x=>x.ValueKind==JsonValueKind.Object)
                .Select(x=>new QuizOption(x.GetProperty("id").GetString()??"",x.GetProperty("text").GetString()??"")).ToArray();
            var correctIds=item.TryGetProperty("correctOptionIds",out var correctValues)&&correctValues.ValueKind==JsonValueKind.Array
                ?correctValues.EnumerateArray().Where(x=>x.ValueKind==JsonValueKind.String).Select(x=>x.GetString()!).Distinct(StringComparer.Ordinal).ToArray()
                :item.TryGetProperty("correctOptionId",out var legacy)&&legacy.ValueKind==JsonValueKind.String?[legacy.GetString()!]:[];
            if(parsed.Length<2||correctIds.Length==0||correctIds.Any(id=>!parsed.Any(x=>x.Id==id)))continue;
            var answerMode=item.TryGetProperty("answerMode",out var mode)&&mode.ValueKind==JsonValueKind.String?mode.GetString()!:correctIds.Length>1?"multiple":"single";
            var explanation=item.TryGetProperty("explanation",out var e)&&e.ValueKind==JsonValueKind.String?e.GetString():null;
            JsonElement? media=item.TryGetProperty("media",out var mediaValue)&&mediaValue.ValueKind==JsonValueKind.Array?mediaValue.Clone():null;
            yield return new QuizQuestion(prompt.GetString()!,parsed,answerMode,correctIds,explanation,media);
        }
    }
    private static void Shuffle<T>(IList<T> items){for(var i=items.Count-1;i>0;i--){var j=RandomNumberGenerator.GetInt32(i+1);(items[i],items[j])=(items[j],items[i]);}}
    private static int ReadInt(JsonElement e,string key,int fallback)=>e.TryGetProperty(key,out var v)&&v.TryGetInt32(out var n)?n:fallback;
    private static bool ReadBool(JsonElement e,string key,bool fallback)=>e.TryGetProperty(key,out var v)&&v.ValueKind is JsonValueKind.True or JsonValueKind.False?v.GetBoolean():fallback;
    private static bool Integer(JsonElement e,string key,int min,int max)=>e.TryGetProperty(key,out var v)&&v.TryGetInt32(out var n)&&n>=min&&n<=max;
    private static bool Boolean(JsonElement e,string key)=>e.TryGetProperty(key,out var v)&&v.ValueKind is JsonValueKind.True or JsonValueKind.False;
    private static GameStartResult RejectStart(string code)=>new(false,code,JsonSerializer.SerializeToElement(new{}),[]);
    private static GameCommandResult Reject(JsonElement state,string code)=>new(false,code,state,[]);
    private static GameCommandResult Accepted(QuizState state,string eventType,object payload)=>
        new(true,null,JsonSerializer.SerializeToElement(state,JsonOptions),[new GameEvent(eventType,JsonSerializer.SerializeToElement(payload,JsonOptions))]);

    private sealed record QuizOption(string Id,string Text);
    private sealed record QuizQuestion(string Prompt,QuizOption[] Options,string AnswerMode,string[] CorrectOptionIds,string? Explanation,JsonElement? Media);
    private sealed record QuizPlayer(string MemberId,string DisplayName);
    private sealed record QuizAnswer(string[] OptionIds,DateTimeOffset AnsweredAt,long ElapsedMilliseconds);
    private sealed record QuizState(string Phase,int Round,int QuestionIndex,QuizQuestion[] Questions,QuizPlayer[] Players,
        Dictionary<string,int> Scores,Dictionary<string,int> CurrentStreaks,Dictionary<string,int> BestStreaks,
        Dictionary<string,QuizAnswer> Answers,DateTimeOffset QuestionStartedAt,DateTimeOffset? QuestionEndsAt,
        int QuestionTimeSeconds,int PointsPerQuestion,bool SpeedBonusEnabled,int SpeedBonusMaxPoints,
        bool StreakBonusEnabled,int StreakBonusEvery,int StreakBonusPoints,bool HostConfirmsNextQuestion,
        int NextQuestionDelaySeconds,DateTimeOffset? TransitionDueAt,bool TimedOut,
        Dictionary<string,int>? PointsEarned=null,Dictionary<string,int>? SpeedBonusEarned=null,Dictionary<string,int>? StreakBonusEarned=null);
}