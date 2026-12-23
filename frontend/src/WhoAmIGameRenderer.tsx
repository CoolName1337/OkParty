import { useEffect, useState } from "react";
import { BookOpen, Check, Flag, RotateCcw, Shuffle, Sparkles } from "lucide-react";
import type { Member } from "./ui-models";

type Player = { memberId: string; displayName: string; identity: string | null; hint?: string | null; guessed: boolean; lost?: boolean; attempts: number; lastGuess?: string | null; guessOrder?: number | null; hasSubmitted?: boolean };
type GuessEntry = { memberId: string; displayName: string; guess: string; correct: boolean; attempt: number; order?: number | null; eliminated?: boolean };
export type WhoAmIState = {
  phase: "preparing" | "playing" | "completed";
  players: Player[];
  maxAttempts: number;
  limitAttempts: boolean;
  showHints: boolean;
  hasPackWords?: boolean;
  winnerMemberId?: string | null;
  guessHistory?: GuessEntry[] | null;
};

export default function WhoAmIGameRenderer({
  active, me, isHost, busy, send, onReturnToLobby
}: {
  active: WhoAmIState;
  me: Member;
  isHost: boolean;
  busy: boolean;
  send: (command: "whoami.guess" | "whoami.submit-word" | "whoami.host.reveal", payload?: Record<string, unknown>) => void;
  onReturnToLobby: () => void;
}) {
  const [guess, setGuess] = useState("");
  const [word, setWord] = useState("");
  const noteKey = "okparty:whoami-notes:" + me.memberId;
  const [notes, setNotes] = useState(() => {
    try { return localStorage.getItem(noteKey) ?? ""; } catch { return ""; }
  });
  useEffect(() => {
    try { localStorage.setItem(noteKey, notes); } catch { /* local storage can be unavailable */ }
  }, [noteKey, notes]);

  const own = active.players.find(player => player.memberId === me.memberId);
  const big = me.isBigScreen;
  const preparing = active.phase === "preparing";
  const done = active.phase === "completed";
  const readyCount = active.players.filter(player => player.hasSubmitted).length;

  return (
    <main className={big ? "whoami-shell whoami-big-screen" : "whoami-shell whoami-player"}>
      <header className="whoami-header">
        <div><span className="eyebrow">OKPARTY · WHO AM I?</span><h1>Кто я?</h1></div>
        <div className="whoami-header-actions">
          {preparing
            ? <span className="whoami-progress">{readyCount} / {active.players.length} подготовили слова</span>
            : <span className="whoami-progress">{active.players.filter(player => player.guessed || player.lost).length} / {active.players.length} завершили</span>}
          {big && isHost && <button className="button secondary whoami-return-button" disabled={busy} onClick={onReturnToLobby}><RotateCcw size={16}/> В лобби</button>}
        </div>
      </header>

      {preparing ? (
        <section className="whoami-preparation">
          <div className="whoami-preparation-icon"><Shuffle size={28}/></div>
          <span className="eyebrow">ПОДГОТОВКА КАРТОЧЕК</span>
          <h2>{big ? "Игроки придумывают слова" : own?.hasSubmitted ? "Твоё слово принято!" : "Придумай слово для другого игрока"}</h2>
          <p>{big
            ? "Каждый участник отправляет одно слово. Когда все будут готовы, слова случайно разойдутся по кругу — никто не получит своё."
            : own?.hasSubmitted
              ? "Отлично! Дождись остальных. Когда все отправят слова, игра начнётся автоматически."
              : "Напиши персонажа, предмет или понятие. Ты получишь слово, которое придумал кто-то другой."}</p>
          <div className="whoami-preparation-progress" role="progressbar" aria-valuemin={0} aria-valuemax={active.players.length} aria-valuenow={readyCount}>
            <span style={{ width: (readyCount / active.players.length * 100) + "%" }}/>
          </div>
          <small>{readyCount} из {active.players.length} игроков готовы</small>
          {!big && own && !own.hasSubmitted && (
            <form className="whoami-word-form" onSubmit={event => {
              event.preventDefault();
              if (word.trim()) { send("whoami.submit-word", { word: word.trim() }); setWord(""); }
            }}>
              <label htmlFor="whoami-word">Твоё слово</label>
              <input id="whoami-word" value={word} onChange={event => setWord(event.target.value)} placeholder="Например, Человек-паук" maxLength={120} autoComplete="off"/>
              <button className="button primary" disabled={busy || !word.trim()}><Check size={16}/> Отправить слово</button>
              {active.hasPackWords && <button type="button" className="button secondary" disabled={busy} onClick={() => send("whoami.submit-word", { fromPack: true })}><Sparkles size={16}/> Взять из пака</button>}
            </form>
          )}
          {!big && own?.hasSubmitted && <div className="whoami-word-submitted"><Check size={18}/> Слово отправлено. Ждём остальных!</div>}
          <div className="whoami-preparation-players">
            {active.players.map(player => <span key={player.memberId}><i className={player.hasSubmitted ? "ready" : ""}/>{player.displayName}{player.hasSubmitted ? " · готов" : " · думает"}</span>)}
          </div>
        </section>
      ) : (
        <>
          <section className="whoami-grid">
            {active.players.map(player => (
              <article className={"whoami-card " + (player.guessed ? "guessed" : player.lost ? "lost" : "")} key={player.memberId}>
                <strong>{player.displayName}{player.memberId === me.memberId && !big ? " · это ты" : ""}</strong>
                {!big && <span>{player.identity ?? "Твоя карточка скрыта"}</span>}
                {!big && player.memberId === me.memberId && player.hint && <small className="whoami-hint">Подсказка: первая буква — {player.hint}</small>}
                {big && player.guessed && <span className="whoami-revealed-word">{player.identity ?? "Слово раскрыто"}</span>}
                {player.guessed && <small><Check size={13}/> {big && player.guessOrder ? <><span>Место</span> {player.guessOrder}</> : "Угадал(а)"}</small>}{player.lost && <small className="whoami-lost-label">Лимит исчерпан · проигрыш</small>}
              </article>
            ))}
          </section>

          {big && (
            <section className="whoami-bigscreen-feed" aria-live="polite">
              <div className="whoami-feed-heading"><div><span className="eyebrow">LIVE · ДОГАДКИ</span><h2>Кто уже угадал?</h2></div><span>{active.guessHistory?.length ?? 0} <small>попыток</small></span></div>
              {!active.guessHistory?.length ? <p className="whoami-feed-empty">Пока никто не сделал первую догадку…</p> : (
                <ol className="whoami-guess-history">{active.guessHistory.map((entry,index)=>(
                  <li className={entry.correct ? "is-correct" : "is-wrong"} key={`${entry.memberId}-${entry.attempt}-${index}`}>
                    <span className="whoami-guess-sequence">{index+1}</span>
                    <div className="whoami-guess-copy"><strong>{entry.displayName}</strong><span>предположил(а): <b>{entry.guess}</b></span></div>
                    <em>{entry.correct ? <>Угадал(а) · <span>Место</span> {entry.order}</> : entry.eliminated ? "Лимит исчерпан · проигрыш" : "Не угадал(а)"}</em>
                  </li>
                ))}</ol>
              )}
            </section>
          )}

          {done ? (
            <section className="whoami-finish">
              <Flag size={28}/>
              <h2>Игра завершена!</h2>
              <p>{active.players.map(player => player.displayName + (big ? "" : ": " + (player.identity ?? ""))).join(" · ")}</p>
            </section>
          ) : !big && own && !own.guessed && !own.lost ? (
            <section className="whoami-guess">
              <h2>Как думаешь, кто ты?</h2>
              <p>Задавай вопросы другим игрокам и введи догадку. Остальные видят твою карточку, а ты — нет.</p>
              <form onSubmit={event => {
                event.preventDefault();
                if (guess.trim()) send("whoami.guess", { guess: guess.trim() });
                setGuess("");
              }}>
                <input value={guess} onChange={event => setGuess(event.target.value)} placeholder="Твоя догадка…" maxLength={100}/>
                <button className="button primary" disabled={busy || !guess.trim()}><Check size={16}/> Проверить</button>
              </form>
              {active.limitAttempts && <small>Попыток: {own.attempts} · Лимит: {active.maxAttempts}</small>}
            </section>
          ) : !big && own?.lost ? (
            <section className="whoami-finish whoami-player-lost"><Flag size={24}/><h2>Ты проиграл(а)!</h2><p>Лимит попыток исчерпан. Твоё слово: <strong>{own.identity}</strong></p></section>
          ) : !big && (
            <p className="whoami-waiting">Ожидай остальных игроков или попроси ведущего раскрыть карточки.</p>
          )}

          {!big && (
            <section className="whoami-notes">
              <div className="whoami-notes-heading"><BookOpen size={18}/><h3>Мои заметки</h3></div>
              <textarea value={notes} onChange={event => setNotes(event.target.value)} rows={4} maxLength={3000} placeholder="Записывай подсказки и свои версии о том, кто ты…"/>
              <small>Заметки видны только тебе и сохраняются на этом устройстве.</small>
            </section>
          )}
        </>
      )}
    </main>
  );
}
