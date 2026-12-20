import { useEffect, useState } from "react";
import type { Member, QuizMediaContent } from "./ui-models";

type QuizOption = { id: string; text: string };
type QuizQuestion = { prompt: string; options: QuizOption[]; answerMode?: "single" | "multiple"; media?: QuizMediaContent[] };
export type QuizState = {
  phase: "question" | "revealed" | "completed";
  round: number;
  questionIndex: number;
  questionCount: number;
  question?: QuizQuestion;
  scores: Record<string, number>;
  players: { memberId: string; displayName: string }[];
  answeredCount: number;
  myAnswer?: string[] | null;
  correctOptionId?: string;
  correctOptionIds?: string[];
  explanation?: string | null;
  questionEndsAt?: string | null;
  questionTimeSeconds: number;
  currentStreaks: Record<string, number>;
  bestStreaks: Record<string, number>;
  pointsEarned?: Record<string, number>;
  answerTimesMilliseconds?: Record<string, number>;
  speedBonusEarned?: Record<string, number>;
  streakBonusEarned?: Record<string, number>;
  myAnswerElapsedMilliseconds?: number | null;
  myPointsEarned?: number;
  mySpeedBonusEarned?: number;
  myStreakBonusEarned?: number;
  hostConfirmsNextQuestion: boolean;
  transitionDueAt?: string | null;
};
type Props = { active: QuizState; me: Member; isHost: boolean; busy: boolean; send: (type: "quiz.answer" | "quiz.host.next", payload?: Record<string, unknown>) => void; onReturnToLobby: () => void };

export default function QuizGameRenderer({ active, me, isHost, busy, send, onReturnToLobby }: Props) {
  const [now, setNow] = useState(Date.now());
  const [selectedOptionIds, setSelectedOptionIds] = useState<string[]>([]);
  useEffect(() => { setSelectedOptionIds([]); }, [active.questionIndex]);
  useEffect(() => { const timer = window.setInterval(() => setNow(Date.now()), 250); return () => window.clearInterval(timer); }, []);
  const remaining = active.phase === "question" && active.questionEndsAt ? Math.max(0, Math.ceil((new Date(active.questionEndsAt).getTime() - now) / 1000)) : 0;
  const progress = active.questionTimeSeconds > 0 ? Math.max(0, Math.min(100, remaining / active.questionTimeSeconds * 100)) : 0;
  const question = active.question;
  const correctOptionIds = active.correctOptionIds?.length ? active.correctOptionIds : active.correctOptionId ? [active.correctOptionId] : [];
  const isMultiple = question?.answerMode === "multiple";
  const toggleOption = (optionId:string) => setSelectedOptionIds(current => current.includes(optionId) ? current.filter(id=>id!==optionId) : [...current,optionId]);
  const answerIsCorrect = (answer:string[]|null|undefined) => !!answer && answer.length===correctOptionIds.length && answer.every(id=>correctOptionIds.includes(id));
  const answered = active.answeredCount ?? 0;
  const scores = [...(active.players ?? [])].sort((a,b)=>(active.scores[b.memberId]??0)-(active.scores[a.memberId]??0));
  const tied = scores.length > 1 && (active.scores[scores[0].memberId] ?? 0) === (active.scores[scores[1].memberId] ?? 0);
  const scoreBoard = <div className="quiz-scoreboard">{scores.map((player,index)=><div className="quiz-score-row" key={player.memberId}><span>{index+1}. {player.displayName} <small>🔥 {active.currentStreaks?.[player.memberId] ?? 0} · рекорд {active.bestStreaks?.[player.memberId] ?? 0}</small>{active.phase==="revealed" && <small>⏱ {active.answerTimesMilliseconds?.[player.memberId] != null ? ((active.answerTimesMilliseconds?.[player.memberId] ?? 0)/1000).toFixed(1)+"с" : "—"} · +{active.pointsEarned?.[player.memberId] ?? 0} · ⚡{active.speedBonusEarned?.[player.memberId] ?? 0} · 🔥{active.streakBonusEarned?.[player.memberId] ?? 0}</small>}</span><strong>{active.scores[player.memberId] ?? 0}</strong></div>)}</div>;

  if (active.phase === "completed") return <main className={me.isBigScreen ? "quiz-screen-shell is-big-screen" : "quiz-player-shell"}>
    <section className="quiz-finish"><div className="eyebrow">QUIZ · ИГРА ЗАВЕРШЕНА</div><h1>Итоги квиза</h1>{scoreBoard}<h2>{tied ? "Ничья!" : scores[0]?.displayName ? "Победитель — " + scores[0].displayName : "Спасибо за игру!"}</h2>{isHost && <button className="button primary" onClick={onReturnToLobby}>Вернуться в комнату</button>}</section>
  </main>;

  if (me.isBigScreen) return <main className="quiz-screen-shell is-big-screen">
    <header className="quiz-screen-header"><div><span className="eyebrow">OKPARTY · QUIZ</span><h1>Вопрос {active.questionIndex + 1}<small> / {active.questionCount}</small></h1></div><div className="quiz-screen-counter">{answered} / {active.players.length} ответили</div></header>
    <section className="quiz-screen-question"><div className="quiz-question-progress"><i style={{width:progress+"%"}}/></div><div className="quiz-timer">{active.phase==="question" ? remaining+" сек" : "Ответ раскрыт"}</div><h2>{question?.prompt}</h2><QuestionMedia items={question?.media}/>
      <div className="quiz-screen-options">{question?.options.map((option,index)=><div key={option.id} className={"quiz-option-card "+(active.phase==="revealed" && correctOptionIds.includes(option.id)?"is-correct":"")}><b>{String.fromCharCode(65+index)}</b><span>{option.text}</span></div>)}</div>
      {active.phase==="revealed" && <div className="quiz-explanation"><strong>Правильный ответ</strong><p>{question?.options.filter(x=>correctOptionIds.includes(x.id)).map(x=>x.text).join(" · ")}</p>{active.explanation && <small>{active.explanation}</small>}{!active.hostConfirmsNextQuestion && active.transitionDueAt && <small className="quiz-auto-next">Автоматический переход через {Math.max(0,Math.ceil((new Date(active.transitionDueAt).getTime()-now)/1000))} сек. Хост может перейти раньше.</small>}</div>}
    </section>
    <footer className="quiz-screen-footer">{scoreBoard}{isHost && active.phase==="revealed" && <button className="button primary" disabled={busy} onClick={()=>send("quiz.host.next")}>{active.questionIndex+1 >= active.questionCount ? "Завершить квиз" : active.hostConfirmsNextQuestion ? "Следующий вопрос" : "Перейти сейчас"}</button>}</footer>
  </main>;

  return <main className="quiz-player-shell">
    <header className="quiz-player-header"><span>QUIZ</span><strong>{active.questionIndex+1} / {active.questionCount}</strong></header>
    <div className="quiz-player-timer"><strong>{active.phase==="question" ? remaining+" сек" : "Результат"}</strong><div><i style={{width:progress+"%"}}/></div></div>
    <section className="quiz-player-question"><div className="eyebrow">ВОПРОС {active.questionIndex+1}</div><h1>{question?.prompt}</h1><QuestionMedia items={question?.media}/>
      {isMultiple && active.phase==="question" && <p className="quiz-answer-hint">Выбери все правильные варианты</p>}
      <div className="quiz-player-options">{question?.options.map((option,index)=><button key={option.id} disabled={busy || active.phase!=="question" || !!active.myAnswer} className={"quiz-player-option "+(active.phase==="revealed" && correctOptionIds.includes(option.id)?"is-correct":(active.myAnswer?.includes(option.id)||selectedOptionIds.includes(option.id))?"is-selected":"")} onClick={()=>isMultiple?toggleOption(option.id):send("quiz.answer",{optionId:option.id})}><b>{String.fromCharCode(65+index)}</b><span>{option.text}</span></button>)}
      {isMultiple && active.phase==="question" && !active.myAnswer && <button className="button primary wide quiz-submit-answer" disabled={busy||selectedOptionIds.length===0} onClick={()=>send("quiz.answer",{optionIds:selectedOptionIds})}>Подтвердить ответ ({selectedOptionIds.length})</button>}</div>
      {active.phase==="question" && active.myAnswer && <div className="quiz-player-feedback"><p className="quiz-waiting-note">Ответ принят. Ждём остальных игроков…</p>{active.myAnswerElapsedMilliseconds != null && <small>Твой ответ за {(active.myAnswerElapsedMilliseconds/1000).toFixed(1)} сек</small>}</div>}
      {active.phase==="revealed" && <div className="quiz-player-result"><strong>{answerIsCorrect(active.myAnswer)?"Верно!":"Правильный ответ"}</strong><p>{question?.options.filter(x=>correctOptionIds.includes(x.id)).map(x=>x.text).join(" · ")}</p>{active.myAnswer && <small>Твой ответ: {question?.options.filter(x=>active.myAnswer?.includes(x.id)).map(x=>x.text).join(" · ")} · {(active.myAnswerElapsedMilliseconds ?? 0)/1000} сек · +{active.myPointsEarned ?? 0} очков</small>}{(active.mySpeedBonusEarned ?? 0)>0 && <small>Бонус за скорость: +{active.mySpeedBonusEarned}</small>}{(active.myStreakBonusEarned ?? 0)>0 && <small>Бонус за серию: +{active.myStreakBonusEarned}</small>}{active.explanation && <small>{active.explanation}</small>}{!active.hostConfirmsNextQuestion && active.transitionDueAt && <small className="quiz-auto-next">Следующий вопрос через {Math.max(0,Math.ceil((new Date(active.transitionDueAt).getTime()-now)/1000))} сек</small>}</div>}
    </section>
    {active.phase==="revealed" && isHost && <button className="button primary wide" disabled={busy} onClick={()=>send("quiz.host.next")}>{active.questionIndex+1>=active.questionCount?"Завершить квиз":active.hostConfirmsNextQuestion?"Следующий вопрос":"Перейти сейчас"}</button>}
    <footer className="quiz-player-scores">{scores.slice(0,4).map((player,index)=><span key={player.memberId}>{index+1}. {player.displayName}: <b>{active.scores[player.memberId]??0}</b></span>)}</footer>
  </main>;
}

function QuestionMedia({items}:{items?:QuizMediaContent[]}){
  if(!items?.length)return null;
  return <div className={"quiz-question-media "+(items.length===1?"single":"multiple")}>{items.map(item=>{
    const src=item.mediaUrl??`/api/v1/media/${item.mediaAssetId}/file`;
    if(item.contentType.startsWith("image/"))return <img key={item.mediaAssetId} src={src} alt={item.altText||item.fileName} loading="eager"/>;
    if(item.contentType.startsWith("video/"))return <video key={item.mediaAssetId} src={src} controls playsInline preload="metadata"/>;
    if(item.contentType.startsWith("audio/"))return <audio key={item.mediaAssetId} src={src} controls preload="metadata"/>;
    return null;
  })}</div>;
}
