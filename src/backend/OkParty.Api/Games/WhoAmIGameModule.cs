using System.Text.Json;
using OkParty.Contracts.Games;
using OkParty.Contracts.Content;
namespace OkParty.Api.Games;
public sealed class WhoAmIGameModule : IGameModule, IGameDefinition, IGamePresetProvider
{
 private static readonly JsonSerializerOptions Options=new(JsonSerializerDefaults.Web);
 private static readonly JsonElement Defaults=JsonDocument.Parse("""{"limitAttempts":true,"maxAttempts":5,"showHints":true,"usePack":true,"customIdentities":[]}""").RootElement.Clone();
 private static readonly JsonElement Schema=JsonDocument.Parse("""{"type":"object","additionalProperties":false,"properties":{"limitAttempts":{"type":"boolean"},"maxAttempts":{"type":"integer","minimum":1,"maximum":20},"showHints":{"type":"boolean"},"usePack":{"type":"boolean"},"customIdentities":{"type":"array","maxItems":24,"items":{"type":"string","minLength":1,"maxLength":120}}}}""").RootElement.Clone();
 public string GameId=>"whoami"; string IGamePresetProvider.GameId=>GameId; public int ContractVersion=>1;
 public GameDefinitionDescriptor Definition{get;}=new("whoami",1,"Кто я?","Угадывай персонажа или предмет на своей карточке, задавая вопросы другим игрокам.",2,24,GameCapability.HostMayPlay|GameCapability.ContentPacks,Array.Empty<GameRoleDefinition>(),new[]{"whoami.identities"});
 public IReadOnlyList<GamePresetDefinition> GetPresets()=>[new("classic","Классика","Каждый игрок угадывает свою карточку.",2,24,true,false,Defaults,Schema)];
 public GameSetupValidation ValidateSetup(GameSetupRequest request,GamePresetDefinition preset){
  if(request.PlayerCount is <2 or >24)return GameSetupValidation.Reject("whoami.player_count_out_of_range");
  if(request.AllowSpectators)return GameSetupValidation.Reject("game.spectators_not_supported");
  var settings=request.Settings.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null?Defaults:request.Settings;
  if(settings.ValueKind!=JsonValueKind.Object)return GameSetupValidation.Reject("game.settings_must_be_object");
  var max=5;if(settings.TryGetProperty("maxAttempts",out var a)){if(a.ValueKind!=JsonValueKind.Number||!a.TryGetInt32(out max))return GameSetupValidation.Reject("whoami.settings_invalid");}
  var limitAttempts=true;if(settings.TryGetProperty("limitAttempts",out var l)){if(l.ValueKind is not (JsonValueKind.True or JsonValueKind.False))return GameSetupValidation.Reject("whoami.settings_invalid");limitAttempts=l.GetBoolean();}
  var hints=true;if(settings.TryGetProperty("showHints",out var h)){if(h.ValueKind is not (JsonValueKind.True or JsonValueKind.False))return GameSetupValidation.Reject("whoami.settings_invalid");hints=h.GetBoolean();}
  var usePack=true;if(settings.TryGetProperty("usePack",out var u)){if(u.ValueKind is not (JsonValueKind.True or JsonValueKind.False))return GameSetupValidation.Reject("whoami.settings_invalid");usePack=u.GetBoolean();}
  var customIdentities=new List<string>();if(settings.TryGetProperty("customIdentities",out var custom)){if(custom.ValueKind!=JsonValueKind.Array||custom.GetArrayLength()>24)return GameSetupValidation.Reject("whoami.settings_invalid");var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);foreach(var item in custom.EnumerateArray()){if(item.ValueKind!=JsonValueKind.String)return GameSetupValidation.Reject("whoami.settings_invalid");var word=item.GetString()?.Trim();if(string.IsNullOrWhiteSpace(word)||word.Length>120||!seen.Add(word))return GameSetupValidation.Reject("whoami.settings_invalid");customIdentities.Add(word);}}
  if(max is <1 or >20)return GameSetupValidation.Reject("whoami.settings_invalid");
  if(!usePack&&customIdentities.Count<request.PlayerCount)return GameSetupValidation.Reject("whoami.not_enough_identities");
  return GameSetupValidation.Accept(preset,JsonSerializer.SerializeToElement(new{limitAttempts,maxAttempts=max,showHints=hints,usePack,customIdentities}));
 }
 public GameStartResult Start(GameStartContext context,JsonElement settings){
  if(context.Participants.Count is <2 or >24)return StartReject("whoami.requires_two_to_twenty_four_players");
  var usePack=!settings.TryGetProperty("usePack",out var usePackValue)||usePackValue.ValueKind!=JsonValueKind.False;
  List<string> identities;
  if(usePack){var pack=context.ContentPacks?.FirstOrDefault(x=>x.ContentTypeId=="whoami.identities");if(pack?.Payload is not JsonElement payload||!payload.TryGetProperty("identities",out var values)||values.ValueKind!=JsonValueKind.Array)return StartReject("whoami.identities_pack_required");identities=values.EnumerateArray().Where(x=>x.ValueKind==JsonValueKind.String).Select(x=>x.GetString()?.Trim()).Where(x=>!string.IsNullOrWhiteSpace(x)).Cast<string>().ToList();}
  else{if(!settings.TryGetProperty("customIdentities",out var values)||values.ValueKind!=JsonValueKind.Array)return StartReject("whoami.custom_words_required");identities=values.EnumerateArray().Where(x=>x.ValueKind==JsonValueKind.String).Select(x=>x.GetString()?.Trim()).Where(x=>!string.IsNullOrWhiteSpace(x)).Cast<string>().ToList();}
  if(identities.Count<context.Participants.Count)return StartReject("whoami.not_enough_identities");
  for(var i=identities.Count-1;i>0;i--){var j=Random.Shared.Next(i+1);(identities[i],identities[j])=(identities[j],identities[i]);}
  var players=context.Participants.Select((p,i)=>new Player(p.MemberId,p.DisplayName,identities[i],false,0)).ToArray();
  var max=settings.TryGetProperty("maxAttempts",out var a)&&a.TryGetInt32(out var parsed)?parsed:5;
  var hints=!settings.TryGetProperty("showHints",out var h)||h.ValueKind==JsonValueKind.True;
  var limitAttempts=!settings.TryGetProperty("limitAttempts",out var limit)||limit.ValueKind==JsonValueKind.True;
  var state=new State("playing",players,max,hints,limitAttempts,null);
  return new(true,null,JsonSerializer.SerializeToElement(state,Options),[new("whoami.started",JsonSerializer.SerializeToElement(new{playerCount=players.Length}))]);
 }
 public GameCommandResult HandleCommand(JsonElement state,GameCommandContext context,string commandType,JsonElement payload){
  var current=state.Deserialize<State>(Options);if(current is null)return Reject(state,"whoami.invalid_state");if(current.Phase=="completed")return Reject(state,"whoami.completed");
  if(commandType=="whoami.host.reveal"){if(context.Role!="Host")return Reject(state,"platform.host_only");return Accept(current with{Phase="completed"},"whoami.revealed",new{});}
  if(commandType!="whoami.guess")return Reject(state,"platform.unknown_command");
  var index=Array.FindIndex(current.Players,x=>x.MemberId==context.MemberId);if(index<0)return Reject(state,"platform.not_a_participant");
  var player=current.Players[index];if(player.Guessed||player.Lost)return Reject(state,"whoami.already_guessed");
  if(current.LimitAttempts&&player.Attempts>=current.MaxAttempts)return Reject(state,"whoami.attempts_exhausted");
  if(!payload.TryGetProperty("guess",out var guess)||guess.ValueKind!=JsonValueKind.String||string.IsNullOrWhiteSpace(guess.GetString()))return Reject(state,"whoami.guess_required");
  var normalizedGuess=guess.GetString()!.Trim();var correct=string.Equals(normalizedGuess,player.Identity,StringComparison.OrdinalIgnoreCase);var attempts=player.Attempts+1;var lost=!correct&&current.LimitAttempts&&attempts>=current.MaxAttempts;var order=correct?current.Players.Count(x=>x.Guessed)+1:(int?)null;var players=current.Players.ToArray();players[index]=player with{Guessed=correct,Lost=lost,Attempts=attempts,LastGuess=normalizedGuess,GuessOrder=order};
  var finished=players.All(x=>x.Guessed||x.Lost);var history=(current.GuessHistory??Array.Empty<GuessEntry>()).Append(new GuessEntry(context.MemberId,player.DisplayName,normalizedGuess,correct,players[index].Attempts,order,lost)).ToArray();var next=current with{Players=players,GuessHistory=history,Phase=finished?"completed":"playing",WinnerMemberId=correct?context.MemberId:current.WinnerMemberId};
  return Accept(next,lost?"whoami.player_lost":correct?"whoami.guess_correct":"whoami.guess_wrong",new{memberId=context.MemberId,displayName=player.DisplayName,guess=normalizedGuess,correct,lost,attempts=players[index].Attempts,order,completed=finished});
 }
 public JsonElement ProjectState(JsonElement state,GameViewer viewer){var current=state.Deserialize<State>(Options);if(current is null)return state.Clone();var bigScreen=viewer.Role=="BigScreen";var projected=current with{Players=current.Players.Select(p=>p with{Identity=bigScreen?(p.Guessed?p.Identity:null):p.MemberId!=viewer.MemberId||current.Phase=="completed"||p.Lost?p.Identity:null}).ToArray(),GuessHistory=bigScreen?current.GuessHistory??Array.Empty<GuessEntry>():null};return JsonSerializer.SerializeToElement(projected,Options);}
 private static GameStartResult StartReject(string code)=>new(false,code,JsonDocument.Parse("{}").RootElement.Clone(),[]);
 private static GameCommandResult Reject(JsonElement state,string code)=>new(false,code,state,[]);
 private static GameCommandResult Accept(State state,string type,object payload)=>new(true,null,JsonSerializer.SerializeToElement(state,Options),[new(type,JsonSerializer.SerializeToElement(payload))]);
 private sealed record Player(string MemberId,string DisplayName,string? Identity,bool Guessed,int Attempts,string? LastGuess=null,int? GuessOrder=null,bool Lost=false);
 private sealed record GuessEntry(string MemberId,string DisplayName,string Guess,bool Correct,int Attempt,int? Order,bool Eliminated=false);
 private sealed record State(string Phase,Player[] Players,int MaxAttempts,bool ShowHints,bool LimitAttempts,string? WinnerMemberId,GuessEntry[]? GuessHistory=null);
}
public sealed class WhoAmIIdentitiesContentType:IContentTypeDefinition{
 public ContentTypeDescriptor Descriptor{get;}=new("whoami.identities","Кто я? — карточки","Список персонажей, предметов или понятий для игры «Кто я?».",1,"identity-list");
 public ContentValidationResult Validate(JsonElement payload,int schemaVersion){if(schemaVersion!=1||payload.ValueKind!=JsonValueKind.Object||!payload.TryGetProperty("identities",out var values)||values.ValueKind!=JsonValueKind.Array||values.GetArrayLength() is <2 or >500)return ContentValidationResult.Reject("content.whoami.identities_invalid");var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);foreach(var item in values.EnumerateArray()){if(item.ValueKind!=JsonValueKind.String)return ContentValidationResult.Reject("content.whoami.identity_invalid");var value=item.GetString()?.Trim();if(string.IsNullOrWhiteSpace(value)||value.Length>120||!seen.Add(value))return ContentValidationResult.Reject("content.whoami.identity_invalid");}return ContentValidationResult.Accept();}
}