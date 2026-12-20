import { ArrowRight, Check, RotateCcw } from "lucide-react";
import type { GameState, Member } from "./ui-models";

type Props = {
  active: GameState;
  me: Member;
  isHost: boolean;
  myTurn: boolean;
  busy: boolean;
  secondsRemaining: number | null;
  aliasTeamNames: string[];
  send: (commandType: "alias.correct" | "alias.skip" | "alias.host.correct" | "alias.host.skip" | "alias.host.pause" | "alias.host.resume") => void;
  onReturnToLobby: () => void;
};

export default function AliasGameRenderer({ active, me, isHost, myTurn, busy, secondsRemaining, aliasTeamNames, send, onReturnToLobby }: Props) {
  const seconds = active.phase === "paused" ? active.pausedRemainingSeconds ?? secondsRemaining ?? 0 : secondsRemaining ?? 0;
  const total = Math.max(1, Number(active.roundDurationSeconds ?? 60));
  const progress = Math.max(0, Math.min(100, seconds / total * 100));
  const scores = Object.keys(active.scores).sort((a,b)=>Number(a)-Number(b));
  const winner = [...scores].sort((a,b)=>(active.scores[b]??0)-(active.scores[a]??0))[0];
  const tied = scores.filter(key=>active.scores[key]===active.scores[winner]).length>1;
  const explainer = active.members.find(member=>member.memberId===active.currentTurnMemberId)?.displayName ?? "игрок";
  const timer = String(Math.floor(seconds/60)).padStart(2,"0")+":"+String(seconds%60).padStart(2,"0");

  if (active.phase === "completed") return <div className="alias-completed-view">
    <div className="eyebrow">ALIAS · МАТЧ ЗАВЕРШЁН</div>
    <h1>{tied ? "Ничья!" : "Победила " + (aliasTeamNames[Number(winner)] ?? "команда") + "!"}</h1>
    <div className="alias-final-scores">{scores.map(key=><div key={key}><span>{aliasTeamNames[Number(key)] ?? ("Команда " + (Number(key)+1))}</span><strong>{active.scores[key]}</strong></div>)}</div>
    {isHost && <button className="button primary" disabled={busy} onClick={onReturnToLobby}><RotateCcw size={18}/> Вернуться в комнату</button>}
    {!isHost && <p>Ожидаем организатора — он вернёт всех в комнату.</p>}
  </div>;

  if (me.isBigScreen) return <div className="alias-bigscreen-view">
    <header className="alias-bigscreen-header"><span>okparty. <i/> ALIAS</span><span className="live-pill"><i/> {active.phase==="paused"?"ПАУЗА":"ИДЁТ ИГРА"}</span><span>РАУНД {active.round}</span></header>
    <main className="alias-bigscreen-main">
      <div className="alias-bigscreen-team"><span>СЕЙЧАС ОБЪЯСНЯЕТ</span><h1>{aliasTeamNames[active.currentTeam] ?? "Команда"}</h1><p>{explainer}</p></div>
      <div className="alias-bigscreen-clock"><strong>{timer}</strong><div className="alias-timer-track"><i style={{width: progress+"%"}}/></div><span>{active.phase==="paused"?"ВРЕМЯ ОСТАНОВЛЕНО":"ДО КОНЦА ХОДА"}</span></div>
      <div className="alias-bigscreen-stats"><div><strong>{active.currentTurnCorrect ?? 0}</strong><span>УГАДАНО</span></div><div><strong>{active.currentTurnSkipped ?? 0}</strong><span>ПРОПУЩЕНО</span></div></div>
    </main>
    <footer className="alias-bigscreen-footer">
      <div className="alias-bigscreen-scores">{scores.map(key=><div className={Number(key)===active.currentTeam?"active":""} key={key}><span>{aliasTeamNames[Number(key)] ?? "Команда"}</span><strong>{active.scores[key]}</strong></div>)}</div>
      {isHost && <button className="alias-screen-pause" disabled={busy} onClick={()=>send(active.phase==="paused"?"alias.host.resume":"alias.host.pause")}>{active.phase==="paused"?"Продолжить":"Пауза"}</button>}
    </footer>
  </div>;

  return <div className="alias-player-view">
    <header className="alias-player-header"><span>ALIAS</span><span className="alias-player-team">{aliasTeamNames[active.currentTeam] ?? "Команда"}</span></header>
    <div className="alias-player-timer"><strong>{timer}</strong><div className="alias-timer-track"><i style={{width: progress+"%"}}/></div></div>
    {myTurn ? <>
      <div className="alias-player-word">{active.currentWord ?? "Загружаем слово…"}</div>
      <div className="alias-player-actions">
        <button className="alias-player-correct" disabled={busy || active.phase!=="playing"} onClick={()=>send("alias.correct")}><Check size={24}/> Угадали</button>
        <button className="alias-player-skip" disabled={busy || active.phase!=="playing"} onClick={()=>send("alias.skip")}><ArrowRight size={24}/> Пропустить</button>
      </div>
    </> : <div className="alias-player-waiting"><span>Сейчас объясняет</span><strong>{explainer}</strong><small>Твой ход будет в следующем раунде</small></div>}
    {isHost && <button className="alias-player-pause" disabled={busy} onClick={()=>send(active.phase==="paused"?"alias.host.resume":"alias.host.pause")}>{active.phase==="paused"?"Продолжить":"Пауза"}</button>}
  </div>;
}
