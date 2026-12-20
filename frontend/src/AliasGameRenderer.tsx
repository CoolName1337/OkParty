import { ArrowRight, Check, X, RotateCcw } from "lucide-react";
import type { GameState, Member } from "./ui-models";

type Props = {
  active: GameState;
  me: Member;
  isHost: boolean;
  myTurn: boolean;
  busy: boolean;
  secondsRemaining: number | null;
  aliasTeamNames: string[];
  send: (commandType: "alias.correct" | "alias.skip" | "alias.penalty" | "alias.host.correct" | "alias.host.skip" | "alias.host.penalty" | "alias.host.pause" | "alias.host.resume") => void;
  onReturnToLobby: () => void;
};

export default function AliasGameRenderer({ active, me, isHost, myTurn, busy, secondsRemaining, aliasTeamNames, send, onReturnToLobby }: Props) {
  const seconds = active.phase === "paused" ? active.pausedRemainingSeconds ?? secondsRemaining ?? 0 : secondsRemaining ?? 0;
  const total = Math.max(1, Number(active.roundDurationSeconds ?? 60));
  const progress = Math.max(0, Math.min(100, seconds / total * 100));
  const scores = Object.keys(active.scores).sort((a,b)=>Number(a)-Number(b));
  const winner = scores.sort((a,b)=>(active.scores[b]??0)-(active.scores[a]??0))[0];
  const tied = scores.filter(key=>active.scores[key]===active.scores[winner]).length>1;
  return <div className={me.isBigScreen ? "game-board big-screen-game-board alias-session" : "game-board alias-session"}>
    <div className="game-board-top"><span className="eyebrow">ALIAS · РАУНД {active.round}</span><span className="live-pill"><i/> {active.phase === "completed" ? "ЗАВЕРШЕНО" : active.phase === "paused" ? "ПАУЗА" : "LIVE"}</span></div>
    {active.phase === "completed" ? <>
      <h2>{tied ? "Ничья!" : `Победила ${aliasTeamNames[Number(winner)] ?? "команда"}!`}</h2>
      <div className="score-row">{scores.map(key=><div key={key}><span>{aliasTeamNames[Number(key)]?.toUpperCase()}</span><strong>{active.scores[key]}</strong></div>)}</div>
      <p>Матч завершён. Можно вернуться в лобби и сыграть ещё раз.</p>
      {isHost && <button className="button primary" disabled={busy} onClick={onReturnToLobby}><RotateCcw size={17}/> Вернуться в комнату</button>}
    </> : <>
      <div className="alias-turn-heading"><span>ХОД КОМАНДЫ</span><h2>{aliasTeamNames[active.currentTeam] ?? "—"}</h2><small>Объясняет: {active.members.find(x=>x.memberId===active.currentTurnMemberId)?.displayName ?? "игрок"}</small></div>
      <div className="alias-timer"><strong>{String(Math.floor(seconds/60)).padStart(2,"0")}:{String(seconds%60).padStart(2,"0")}</strong><div className="alias-timer-track"><i style={{width:`${progress}%`}}/></div><small>{active.phase === "paused" ? "ВРЕМЯ ОСТАНОВЛЕНО" : "ОСТАЛОСЬ ВРЕМЕНИ"}</small></div>
      {myTurn && !me.isBigScreen && <div className="alias-current-word"><strong>{active.currentWord ?? "Подготавливаем слово…"}</strong>{!!active.forbiddenWords?.length && <small>НЕ ГОВОРИТЬ: {active.forbiddenWords.join(" · ")}</small>}</div>}
      <div className="alias-turn-stats"><div><strong>{active.currentTurnCorrect ?? 0}</strong><span>УГАДАНО ЗА ХОД</span></div><div><strong>{active.currentTurnSkipped ?? 0}</strong><span>ПРОПУЩЕНО</span></div><div><strong>{active.currentCardIndex}</strong><span>СЛОВ ПРОЙДЕНО</span></div></div>
      <div className="score-row">{scores.map(key=><div key={key}><span>{aliasTeamNames[Number(key)]?.toUpperCase()}</span><strong>{active.scores[key]}</strong></div>)}</div>
      {active.phase === "playing" && (myTurn || isHost && me.isBigScreen) && <div className="game-actions"><button className="button correct" disabled={busy} onClick={()=>send(myTurn?"alias.correct":"alias.host.correct")}><Check size={18}/> Угадали</button><button className="button skip" disabled={busy} onClick={()=>send(myTurn?"alias.skip":"alias.host.skip")}><ArrowRight size={18}/> Пропустить</button><button className="button penalty" disabled={busy} onClick={()=>send(myTurn?"alias.penalty":"alias.host.penalty")}><X size={18}/> Запретное слово (−1)</button></div>}
      {isHost && <div className="alias-host-actions"><button className="button secondary" disabled={busy} onClick={()=>send(active.phase==="paused"?"alias.host.resume":"alias.host.pause")}>{active.phase==="paused"?"Продолжить":"Пауза"}</button></div>}
      <div className="team-rosters">{aliasTeamNames.map((name,team)=><section key={team}><strong>{name}</strong>{active.members.filter(member=>member.team===team).map(member=><span className={member.memberId===active.currentTurnMemberId?"team-player active":"team-player"} key={member.memberId}>{member.displayName}{member.memberId===active.currentTurnMemberId?" · объясняет":""}</span>)}</section>)}</div>
    </>}
  </div>;
}
