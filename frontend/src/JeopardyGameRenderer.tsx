import { useEffect, useState, type CSSProperties } from "react";
import type { Member } from "./ui-models";

type QuestionMedia={mediaAssetId:string;contentType:string;fileName:string;mediaUrl?:string};
type JeopardyQuestion={prompt:string;points:number;answer?:string|null;explanation?:string|null;media?:QuestionMedia[]};
type JeopardyCategory={title:string;questions:{points:number;used:boolean}[]};
export type JeopardyState={phase:string;categories:JeopardyCategory[];contestants:{memberId:string;displayName:string;score:number}[];activeCategoryIndex:number|null;activeQuestionIndex:number|null;question?:JeopardyQuestion|null;buzzedMemberId:string|null;lockedOutMemberIds:string[];dueAt:string|null;buzzWindowSeconds:number;answerWindowSeconds:number;isHost:boolean;myBuzzed:boolean;canBuzz:boolean;revealed:boolean};
type Props={active:JeopardyState;me:Member;isHost:boolean;busy:boolean;send:(type:"jeopardy.host.select"|"jeopardy.buzz"|"jeopardy.host.correct"|"jeopardy.host.wrong"|"jeopardy.host.reveal"|"jeopardy.host.next",payload?:Record<string,unknown>)=>void;onReturnToLobby:()=>void};
export default function JeopardyGameRenderer({active,me,isHost,busy,send,onReturnToLobby}:Props){
 const [now,setNow]=useState(Date.now());
 useEffect(()=>{const timer=window.setInterval(()=>setNow(Date.now()),200);return()=>window.clearInterval(timer);},[]);
 const remaining=active.dueAt?Math.max(0,Math.ceil((new Date(active.dueAt).getTime()-now)/1000)):0;
 const scores=[...active.contestants].sort((a,b)=>b.score-a.score);
 const current=active.question;
 const media=current?.media??[];
 const mediaView=media.map(item=>{const src=item.mediaUrl??"/api/v1/media/"+item.mediaAssetId+"/file";return item.contentType.startsWith("video/")?<video key={item.mediaAssetId} src={src} controls playsInline/>:item.contentType.startsWith("audio/")?<audio key={item.mediaAssetId} src={src} controls/>:<img key={item.mediaAssetId} src={src} alt={item.fileName}/>;});
 if(active.phase==="completed")return <main className="jeopardy-session jeopardy-results"><div className="eyebrow">OKPARTY · СВОЯ ИГРА</div><h1>Игра завершена</h1><div className="jeopardy-leaderboard">{scores.map((p,i)=><div key={p.memberId}><span>{i+1}. {p.displayName}</span><strong>{p.score}</strong></div>)}</div>{isHost&&<button className="button primary" onClick={onReturnToLobby}>Вернуться в комнату</button>}</main>;
 if(active.phase==="board")return <main className={"jeopardy-session "+(me.isBigScreen?"is-big-screen":"is-controller")}>
  <header className="jeopardy-session-header"><div><div className="eyebrow">OKPARTY · СВОЯ ИГРА</div><h1>Выбери вопрос</h1></div><ScoreStrip scores={scores}/></header>
  <div className="jeopardy-board" style={{"--jeopardy-columns":active.categories.length} as CSSProperties}>
   {active.categories.map((category,ci)=><section className="jeopardy-board-category" key={ci}><h2>{category.title}</h2>{category.questions.map((cell,qi)=><button key={qi} disabled={!isHost||busy||cell.used} onClick={()=>send("jeopardy.host.select",{categoryIndex:ci,questionIndex:qi})}>{cell.used?"—":cell.points}</button>)}</section>)}
  </div>{!isHost&&<p className="jeopardy-player-note">Ведущий выбирает вопросы на общем экране. Следи за табло!</p>}
 </main>;
 return <main className={"jeopardy-session "+(me.isBigScreen?"is-big-screen":"is-controller")}>
  <header className="jeopardy-session-header"><div><div className="eyebrow">ВОПРОС · {current?.points??0} ОЧКОВ</div><h1>{active.categories[active.activeCategoryIndex??0]?.title}</h1></div><div className="jeopardy-countdown">{active.phase==="buzzing"?"Жми первым":active.phase==="answering"?"Ответ игрока":"Проверка ответа"}<strong>{remaining>0?remaining+"с":"—"}</strong></div></header>
  <section className="jeopardy-question-stage"><h2>{current?.prompt}</h2><div className="jeopardy-question-media">{mediaView}</div>
   {active.phase==="buzzing"&&<div className="jeopardy-buzz-area">{isHost?<p>Игроки могут нажимать кнопку. Первый получит право ответа.</p>:<button className="jeopardy-buzzer" disabled={busy||!active.canBuzz} onClick={()=>send("jeopardy.buzz")}>{active.myBuzzed?"ТЫ НАЖАЛ!":active.lockedOutMemberIds.includes(me.memberId)?"ПОПЫТКА ИСПОЛЬЗОВАНА":"ЖМИ!"}</button>}</div>}
   {active.phase==="answering"&&<div className="jeopardy-answering"><strong>{active.contestants.find(p=>p.memberId===active.buzzedMemberId)?.displayName??"Игрок"} отвечает</strong>{isHost?<div className="jeopardy-host-actions"><button className="button primary" disabled={busy} onClick={()=>send("jeopardy.host.correct")}>Верно · +{current?.points}</button><button className="button secondary" disabled={busy} onClick={()=>send("jeopardy.host.wrong")}>Неверно</button></div>:<p>Ответь вслух. Ведущий подтвердит результат.</p>}</div>}
   {isHost&&active.phase!=="review"&&current?.answer&&<details className="jeopardy-host-answer"><summary>Ответ для ведущего · показать</summary><strong>{current.answer}</strong>{current.explanation&&<p>{current.explanation}</p>}</details>}
   {active.phase==="review"&&<div className="jeopardy-reveal"><div className="eyebrow">ПРАВИЛЬНЫЙ ОТВЕТ</div><h2>{current?.answer??"Ответ раскрыт ведущим"}</h2>{current?.explanation&&<p>{current.explanation}</p>}{isHost&&<button className="button primary" disabled={busy} onClick={()=>send("jeopardy.host.next")}>К табло / завершить</button>}</div>}
   {active.phase==="buzzing"&&isHost&&<button className="button secondary" disabled={busy} onClick={()=>send("jeopardy.host.reveal")}>Никто не ответил · раскрыть</button>}
  </section><footer className="jeopardy-session-footer"><ScoreStrip scores={scores}/></footer>
 </main>;
}
function ScoreStrip({scores}:{scores:{memberId:string;displayName:string;score:number}[]}){return <div className="jeopardy-score-strip">{scores.map((p,i)=><div key={p.memberId}><span>{i+1}. {p.displayName}</span><strong>{p.score}</strong></div>)}</div>}
