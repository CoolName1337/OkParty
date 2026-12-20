import { useEffect, useRef, type PointerEvent } from "react";
import { ArrowLeft, ArrowRight, Check, RotateCcw, Play, Clock3 } from "lucide-react";
import type { GameState, Member } from "./ui-models";

type Command = "alias.correct" | "alias.skip" | "alias.host.correct" | "alias.host.skip" | "alias.host.pause" | "alias.host.resume" | "alias.start_turn" | "alias.host.review-word" | "alias.host.finish-review";
type Props = {
  active: GameState;
  me: Member;
  isHost: boolean;
  myTurn: boolean;
  busy: boolean;
  secondsRemaining: number | null;
  aliasTeamNames: string[];
  send: (commandType: Command, payload?: Record<string, unknown>) => void;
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
  const words = active.turnWords ?? [];
  const wordCardRef = useRef<HTMLDivElement | null>(null);
  const pointer = useRef<{ id: number; startX: number; deltaX: number } | null>(null);
  const canAnswer = myTurn && !busy && ["playing", "resolving"].includes(active.phase);
  useEffect(() => {
    const card = wordCardRef.current;
    if (!card) return;
    card.classList.remove("is-dragging", "swipe-accepted");
    card.style.transform = "";
    card.style.opacity = "";
    pointer.current = null;
  }, [active.currentWord, active.phase]);
  const handlePointerDown = (event: PointerEvent<HTMLDivElement>) => {
    if (!canAnswer || (event.pointerType === "mouse" && event.button !== 0)) return;
    pointer.current = { id: event.pointerId, startX: event.clientX, deltaX: 0 };
    event.currentTarget.setPointerCapture(event.pointerId);
    event.currentTarget.classList.add("is-dragging");
  };
  const handlePointerMove = (event: PointerEvent<HTMLDivElement>) => {
    const drag = pointer.current;
    if (!drag || drag.id !== event.pointerId) return;
    const delta = Math.max(-220, Math.min(220, event.clientX - drag.startX));
    drag.deltaX = delta;
    event.currentTarget.style.transform = `translate3d(${delta}px, 0, 0) rotate(${delta * 0.035}deg)`;
  };
  const resetWordCard = (card: HTMLDivElement) => {
    card.classList.remove("is-dragging", "swipe-accepted");
    card.style.transform = "";
    card.style.opacity = "";
  };
  const handlePointerUp = (event: PointerEvent<HTMLDivElement>) => {
    const drag = pointer.current;
    if (!drag || drag.id !== event.pointerId) return;
    pointer.current = null;
    const card = event.currentTarget;
    const delta = drag.deltaX;
    if (Math.abs(delta) < 78 || !canAnswer) {
      resetWordCard(card);
      return;
    }
    const correct = delta > 0;
    card.classList.remove("is-dragging");
    card.classList.add("swipe-accepted");
    card.style.transform = `translate3d(${correct ? "115%" : "-115%"}, 0, 0) rotate(${correct ? 12 : -12}deg)`;
    send(correct ? "alias.correct" : "alias.skip");
  };
  const handlePointerCancel = (event: PointerEvent<HTMLDivElement>) => {
    if (!pointer.current || pointer.current.id !== event.pointerId) return;
    pointer.current = null;
    resetWordCard(event.currentTarget);
  };
  const scoreboard = <div className="alias-player-scores">{scores.map(key=><div className={Number(key)===active.currentTeam?"active":""} key={key}><span>{aliasTeamNames[Number(key)] ?? ("Команда "+(Number(key)+1))}</span><strong>{active.scores[key] ?? 0}</strong></div>)}</div>;
  const reviewPanel = <section className="alias-review-panel">
    <div className="eyebrow">ПРОВЕРКА РАУНДА · {aliasTeamNames[active.currentTeam] ?? "Команда"}</div>
    <h2>Результаты хода</h2>
    {words.length ? <div className="alias-review-words">{words.map((word,index)=><div className={word.correct?"correct":"skipped"} key={index}>
      <span>{word.correct?"✓":"↷"}</span><strong>{word.text}</strong>
      {isHost && <div><button disabled={busy || word.correct} onClick={()=>send("alias.host.review-word",{wordIndex:index,correct:true})}>Засчитать</button><button disabled={busy || !word.correct} onClick={()=>send("alias.host.review-word",{wordIndex:index,correct:false})}>Снять</button></div>}
      {!isHost && <small>{word.correct?"Угадано":"Пропущено"}</small>}
    </div>)}</div> : <p>В этом ходе слов не было.</p>}
    <div className="alias-review-summary"><span>Угадано: <b>{active.currentTurnCorrect ?? 0}</b></span><span>Пропущено: <b>{active.currentTurnSkipped ?? 0}</b></span></div>
    {isHost && <button className="button primary" disabled={busy} onClick={()=>send("alias.host.finish-review")}>Подтвердить результат и передать ход <ArrowRight size={17}/></button>}
    {!isHost && <p>Организатор проверяет результат хода.</p>}
  </section>;

  if (active.phase === "completed") return <div className="alias-completed-view">
    <div className="eyebrow">ALIAS · МАТЧ ЗАВЕРШЁН</div>
    <h1>{tied ? "Ничья!" : "Победила " + (aliasTeamNames[Number(winner)] ?? "команда") + "!"}</h1>
    <div className="alias-final-scores">{scores.map(key=><div key={key}><span>{aliasTeamNames[Number(key)] ?? ("Команда " + (Number(key)+1))}</span><strong>{active.scores[key]}</strong></div>)}</div>
    {isHost && <button className="button primary" disabled={busy} onClick={onReturnToLobby}><RotateCcw size={18}/> Вернуться в комнату</button>}
    {!isHost && <p>Ожидаем организатора — он вернёт всех в комнату.</p>}
  </div>;

  if (me.isBigScreen) return <div className="alias-bigscreen-view">
    <header className="alias-bigscreen-header"><span>okparty. <i/> ALIAS</span><span className="live-pill"><i/> {active.phase==="paused"?"ПАУЗА":active.phase==="resolving"?"ПОСЛЕДНЕЕ СЛОВО":active.phase==="review"?"ПРОВЕРКА РАУНДА":active.phase==="ready"?"СЛЕДУЮЩИЙ ХОД":"ИДЁТ ИГРА"}</span><span>РАУНД {active.round}</span></header>
    {active.phase === "review" ? reviewPanel : <main className="alias-bigscreen-main">
      <div className="alias-bigscreen-team"><span>{active.phase==="ready"?"ГОТОВИТСЯ К ХОДУ":"СЕЙЧАС ОБЪЯСНЯЕТ"}</span><h1>{aliasTeamNames[active.currentTeam] ?? "Команда"}</h1><p>{explainer}</p></div>
      <div className="alias-bigscreen-clock"><strong>{timer}</strong><div className="alias-timer-track"><i style={{width: progress+"%"}}/></div><span>{active.phase==="resolving"?"ТАЙМЕР ЗАКОНЧИЛСЯ · ЗАВЕРШИТЕ ПОСЛЕДНЕЕ СЛОВО":active.phase==="paused"?"ВРЕМЯ ОСТАНОВЛЕНО":active.phase==="ready"?"ОЖИДАЕМ ПОДТВЕРЖДЕНИЯ ИГРОКА":"ДО КОНЦА ХОДА"}</span></div>
      <div className="alias-bigscreen-word-feed">{words.length ? words.slice(-5).map((word,index)=><div className={word.correct?"correct":"skipped"} key={index}><i>{word.correct?"✓":"↷"}</i>{word.text}</div>) : <span>Угаданные и пропущенные слова появятся здесь</span>}</div>
    </main>}
    <footer className="alias-bigscreen-footer">
      <div className="alias-bigscreen-scores">{scoreboard}</div>
      {isHost && active.phase==="playing" && <button className="alias-screen-pause" disabled={busy} onClick={()=>send("alias.host.pause")} >Пауза</button>}
      {isHost && active.phase==="paused" && <button className="alias-screen-pause" disabled={busy} onClick={()=>send("alias.host.resume")}>Продолжить</button>}
    </footer>
  </div>;

  return <div className="alias-player-view">
    <header className="alias-player-header"><span>ALIAS</span><span className="alias-player-team">{aliasTeamNames[active.currentTeam] ?? "Команда"}</span></header>
    {scoreboard}
    {active.phase==="review" ? (isHost ? reviewPanel : <div className="alias-player-waiting"><span>Ход завершён</span><strong>Ожидаем проверки результата</strong></div>) :
      active.phase==="ready" ? <div className="alias-player-waiting">
        <span>СЛЕДУЮЩИЙ ХОД</span><strong>{aliasTeamNames[active.currentTeam] ?? "Команда"}</strong>
        {myTurn ? <button className="button primary" disabled={busy} onClick={()=>send("alias.start_turn")}><Play size={19}/> Начать ход</button> : <small>Ожидаем подтверждения игрока {explainer}</small>}
      </div> :
      <>
        <div className="alias-player-timer"><strong>{timer}</strong><div className="alias-timer-track"><i style={{width: progress+"%"}}/></div>{active.phase==="resolving" && <span className="alias-pending-word-note"><Clock3 size={14}/> Время вышло — заверши последнее слово</span>}</div>
        {myTurn ? <>
          <div ref={wordCardRef} className="alias-player-word" onPointerDown={handlePointerDown} onPointerMove={handlePointerMove} onPointerUp={handlePointerUp} onPointerCancel={handlePointerCancel}>{active.currentWord ?? "Загружаем слово…"}</div>
          <div className="alias-player-swipe-hint"><span>← Пропустить</span><span>Угадали →</span></div>
          <div className="alias-player-actions">
            <button className="alias-player-skip" disabled={busy || !["playing","resolving"].includes(active.phase)} onClick={()=>send("alias.skip")}><ArrowLeft size={24}/> Пропустить</button>
            <button className="alias-player-correct" disabled={busy || !["playing","resolving"].includes(active.phase)} onClick={()=>send("alias.correct")}><Check size={24}/> Угадали <ArrowRight size={20}/></button>
          </div>
        </> : <div className="alias-player-waiting"><span>СЕЙЧАС ОБЪЯСНЯЕТ</span><strong>{explainer}</strong><small>Твой ход будет позже</small></div>}
      </>}
    {isHost && active.phase==="playing" && <button className="alias-player-pause" disabled={busy} onClick={()=>send("alias.host.pause")}>Пауза</button>}
    {isHost && active.phase==="paused" && <button className="alias-player-pause" disabled={busy} onClick={()=>send("alias.host.resume")}>Продолжить</button>}
  </div>;
}
