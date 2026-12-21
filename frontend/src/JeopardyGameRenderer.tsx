import { useEffect, useState, type CSSProperties } from "react";
import type { Member } from "./ui-models";

type QuestionMedia={mediaAssetId:string;contentType:string;fileName:string;mediaUrl?:string};
type JeopardyQuestion={prompt:string;points:number;answer?:string|null;explanation?:string|null;media?:QuestionMedia[]};
type JeopardyCategory={title:string;questions:{points:number;used:boolean}[]};
export type JeopardyState={phase:string;categories:JeopardyCategory[];contestants:{memberId:string;displayName:string;score:number}[];activeCategoryIndex:number|null;activeQuestionIndex:number|null;question?:JeopardyQuestion|null;buzzedMemberId:string|null;lockedOutMemberIds:string[];dueAt:string|null;buzzWindowSeconds:number;answerWindowSeconds:number;isHost:boolean;myBuzzed:boolean;canBuzz:boolean;revealed:boolean};
type Props={active:JeopardyState;me:Member;isHost:boolean;busy:boolean;locale:"ru"|"en";send:(type:"jeopardy.host.select"|"jeopardy.buzz"|"jeopardy.host.correct"|"jeopardy.host.wrong"|"jeopardy.host.reveal"|"jeopardy.host.next",payload?:Record<string,unknown>)=>void;onReturnToLobby:()=>void};
export default function JeopardyGameRenderer({active,me,isHost,busy,locale,send,onReturnToLobby}:Props){
 const en=locale==="en";
 const t=en?{game:"OKPARTY · JEOPARDY",completed:"Game over",choose:"Choose a question",first:"Buzz first",answering:"Player answering",review:"Answer review",playerNote:"The host chooses questions on the shared screen. Keep an eye on the board!",hostBuzz:"Players can buzz now. The first player gets to answer.",buzz:"BUZZ!",buzzed:"YOU BUZZED!",used:"ATTEMPT USED",answeringPlayer:"is answering",sayAnswer:"Answer out loud. The host will confirm the result.",correct:"Correct",wrong:"Incorrect",hostAnswer:"Host answer · reveal",answer:"CORRECT ANSWER",hiddenAnswer:"Answer revealed by host",next:"Back to board / finish",nobody:"No one answered · reveal",points:"POINTS",question:"QUESTION",backLobby:"Return to room"}:{game:"OKPARTY · СВОЯ ИГРА",completed:"Игра завершена",choose:"Выбери вопрос",first:"Жми первым",answering:"Ответ игрока",review:"Проверка ответа",playerNote:"Ведущий выбирает вопросы на общем экране. Следи за табло!",hostBuzz:"Игроки могут нажимать кнопку. Первый получит право ответа.",buzz:"ЖМИ!",buzzed:"ТЫ НАЖАЛ!",used:"ПОПЫТКА ИСПОЛЬЗОВАНА",answeringPlayer:"отвечает",sayAnswer:"Ответь вслух. Ведущий подтвердит результат.",correct:"Верно",wrong:"Неверно",hostAnswer:"Ответ для ведущего · показать",answer:"ПРАВИЛЬНЫЙ ОТВЕТ",hiddenAnswer:"Ответ раскрыт ведущим",next:"К табло / завершить",nobody:"Никто не ответил · раскрыть",points:"ОЧКОВ",question:"ВОПРОС",backLobby:"Вернуться в комнату"};
 const [now,setNow]=useState(Date.now());
 useEffect(()=>{const timer=window.setInterval(()=>setNow(Date.now()),200);return()=>window.clearInterval(timer);},[]);
 const remaining=active.dueAt?Math.max(0,Math.ceil((new Date(active.dueAt).getTime()-now)/1000)):0;
 const scores=[...active.contestants].sort((a,b)=>b.score-a.score);
 const current=active.question;
 const media=current?.media??[];
 const mediaView=media.map(item=>{const src=item.mediaUrl??"/api/v1/media/"+item.mediaAssetId+"/file";return item.contentType.startsWith("video/")?<video key={item.mediaAssetId} src={src} controls playsInline/>:item.contentType.startsWith("audio/")?<audio key={item.mediaAssetId} src={src} controls/>:<img key={item.mediaAssetId} src={src} alt={item.fileName}/>;});
 if(active.phase==="completed")return <main className="jeopardy-session jeopardy-results"><div className="eyebrow">{t.game}</div><h1>{t.completed}</h1><div className="jeopardy-leaderboard">{scores.map((p,i)=><div key={p.memberId}><span>{i+1}. {p.displayName}</span><strong>{p.score}</strong></div>)}</div>{isHost&&<button className="button primary" onClick={onReturnToLobby}>{t.backLobby}</button>}</main>;
 if(active.phase==="board")return <main className={"jeopardy-session "+(me.isBigScreen?"is-big-screen":"is-controller")}>
  <header className="jeopardy-session-header"><div><div className="eyebrow">{t.game}</div><h1>{t.choose}</h1></div><ScoreStrip scores={scores}/></header>
  <div className="jeopardy-board" style={{"--jeopardy-columns":active.categories.length} as CSSProperties}>
   {active.categories.map((category,ci)=><section className="jeopardy-board-category" key={ci}><h2>{category.title}</h2>{category.questions.map((cell,qi)=><button key={qi} disabled={!isHost||busy||cell.used} onClick={()=>send("jeopardy.host.select",{categoryIndex:ci,questionIndex:qi})}>{cell.used?"—":cell.points}</button>)}</section>)}
  </div>{!isHost&&<p className="jeopardy-player-note">{t.playerNote}</p>}
 </main>;
 return <main className={"jeopardy-session "+(me.isBigScreen?"is-big-screen":"is-controller")}>
  <header className="jeopardy-session-header"><div><div className="eyebrow">{t.question} · {current?.points??0} {t.points}</div><h1>{active.categories[active.activeCategoryIndex??0]?.title}</h1></div><div className="jeopardy-countdown">{active.phase==="buzzing"?t.first:active.phase==="answering"?t.answering:t.review}<strong>{remaining>0?remaining+(en?"s":"с"):"—"}</strong></div></header>
  <section className="jeopardy-question-stage"><h2>{current?.prompt}</h2><div className="jeopardy-question-media">{mediaView}</div>
   {active.phase==="buzzing"&&<div className="jeopardy-buzz-area">{isHost?<p>{t.hostBuzz}</p>:<button className="jeopardy-buzzer" disabled={busy||!active.canBuzz} onClick={()=>send("jeopardy.buzz")}>{active.myBuzzed?t.buzzed:active.lockedOutMemberIds.includes(me.memberId)?t.used:t.buzz}</button>}</div>}
   {active.phase==="answering"&&<div className="jeopardy-answering"><strong>{active.contestants.find(p=>p.memberId===active.buzzedMemberId)?.displayName??(en?"Player":"Игрок")} {t.answeringPlayer}</strong>{isHost?<div className="jeopardy-host-actions"><button className="button primary" disabled={busy} onClick={()=>send("jeopardy.host.correct")}>{t.correct} · +{current?.points}</button><button className="button secondary" disabled={busy} onClick={()=>send("jeopardy.host.wrong")}>{t.wrong}</button></div>:<p>{t.sayAnswer}</p>}</div>}
   {isHost&&active.phase!=="review"&&current?.answer&&<details className="jeopardy-host-answer"><summary>{t.hostAnswer}</summary><strong>{current.answer}</strong>{current.explanation&&<p>{current.explanation}</p>}</details>}
   {active.phase==="review"&&<div className="jeopardy-reveal"><div className="eyebrow">{t.answer}</div><h2>{current?.answer??t.hiddenAnswer}</h2>{current?.explanation&&<p>{current.explanation}</p>}{isHost&&<button className="button primary" disabled={busy} onClick={()=>send("jeopardy.host.next")}>{t.next}</button>}</div>}
   {active.phase==="buzzing"&&isHost&&<button className="button secondary" disabled={busy} onClick={()=>send("jeopardy.host.reveal")}>{t.nobody}</button>}
  </section><footer className="jeopardy-session-footer"><ScoreStrip scores={scores}/></footer>
 </main>;
}
function ScoreStrip({scores}:{scores:{memberId:string;displayName:string;score:number}[]}){return <div className="jeopardy-score-strip">{scores.map((p,i)=><div key={p.memberId}><span>{i+1}. {p.displayName}</span><strong>{p.score}</strong></div>)}</div>}
