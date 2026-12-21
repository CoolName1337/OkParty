import { useCallback, useEffect, useMemo, useState } from "react";
import { ArrowLeft, Check, LoaderCircle, Plus, Trash2, X, Layers3, Sparkles, Trophy } from "lucide-react";
import type { Account, ContentItem, MediaAssetReference } from "./ui-models";
import MediaAssetPicker from "./MediaAssetPicker";

type QuestionType = "button" | "wager" | "secret" | "all" | "allWager";
type QuestionDraft = { points:number; type:QuestionType; prompt:string; answer:string; explanation:string; media:MediaAssetReference[]; answerMedia:MediaAssetReference[] };
type CategoryDraft = { title:string; questions:QuestionDraft[] };
type RoundDraft = { title:string; categories:CategoryDraft[] };
const questionTypes:QuestionType[]=["button","wager","secret","all","allWager"];
const blankQuestion=(points=100):QuestionDraft=>({points,type:"button",prompt:"",answer:"",explanation:"",media:[],answerMedia:[]});
const blankFinalQuestion=():QuestionDraft=>({...blankQuestion(1000),type:"allWager"});
const blankCategory=(index:number,locale:"ru"|"en"):CategoryDraft=>({title:(locale==="en"?"Category ":"Категория ")+(index+1),questions:[blankQuestion()]});
const blankRound=(index:number,locale:"ru"|"en"):RoundDraft=>({title:(locale==="en"?"Round ":"Раунд ")+(index+1),categories:[blankCategory(0,locale)]});
const questionTypeLabel=(type:QuestionType,en:boolean)=>({
 button:en?"Buzz first":"На кнопку",
 wager:en?"Auction":"Со ставкой",
 secret:en?"Secret hand-off":"Секрет",
 all:en?"Everyone answers":"Для всех",
 allWager:en?"Everyone + wager":"Для всех со ставкой"
}[type]);
const request=async<T,>(path:string,init?:RequestInit):Promise<T>=>{
 const response=await fetch(path,{...init,credentials:"include",headers:{"Content-Type":"application/json",...init?.headers}});
 if(!response.ok){let message="Не удалось сохранить игру";try{const body=await response.json();message=body.title??body.error??message;}catch{}throw new Error(message);}
 return response.json() as Promise<T>;
};
export default function JeopardyContentStudio({account,onBack,initialItemId,locale}:{account:Account|null;onBack:()=>void;initialItemId?:string|null;locale:"ru"|"en"}){
 const en=locale==="en";
 const t=en?{
  back:"Back to Studio",needAccount:"A OkParty account is required",accountHint:"Sign in to save your own games.",builder:"JEOPARDY STUDIO",heading:"Create your",headingEm:"own game.",intro:"Build rounds, categories and questions. Pick a question mechanic and add media for the prompt and reveal.",
  editing:"EDITING",newGame:"NEW GAME",editBoard:"Edit game",createBoard:"New game",published:"Published",private:"Private",name:"GAME TITLE",namePlaceholder:"The Big Music Battle",description:"DESCRIPTION",descriptionPlaceholder:"What is this game about?",
  addRound:"Add round",addCategory:"Add category",addQuestion:"Add question",category:"Category",question:"Question",points:"Points",prompt:"Question text",answer:"Correct answer · host only",explanation:"Explanation · optional",questionMedia:"Media in question",answerMedia:"Media after reveal",type:"Question mechanic",final:"Final round",finalHint:"One final question with a topic chosen by the host.",finalTopic:"Final topic",finalQuestion:"Final question",finalAnswer:"Final answer",
  publish:"Publish",unpublish:"Make private",saveVersion:"Save version",createPrivate:"Create private game",rounds:"Rounds",categories:"Categories",delete:"Delete",maxRounds:"Maximum 5 rounds",maxCategories:"Maximum 7 categories",maxQuestions:"Maximum 10 questions",validation:"Every round needs a category and every category needs at least one complete question."
 }:{
  back:"Назад в Studio",needAccount:"Нужен аккаунт OkParty",accountHint:"Сохранять собственные игры можно после входа.",builder:"JEOPARDY STUDIO",heading:"Создай",headingEm:"свою игру.",intro:"Собирай раунды, категории и вопросы. Выбирай механику ответа и добавляй медиа к вопросу и раскрытию.",
  editing:"РЕДАКТИРОВАНИЕ",newGame:"НОВАЯ ИГРА",editBoard:"Изменить игру",createBoard:"Новая игра",published:"Опубликовано",private:"Приватная",name:"НАЗВАНИЕ ИГРЫ",namePlaceholder:"Большая музыкальная битва",description:"ОПИСАНИЕ",descriptionPlaceholder:"О чём будет эта игра?",
  addRound:"Добавить раунд",addCategory:"Добавить категорию",addQuestion:"Добавить вопрос",category:"Категория",question:"Вопрос",points:"Очки",prompt:"Текст вопроса",answer:"Правильный ответ · виден ведущему",explanation:"Пояснение · необязательно",questionMedia:"Медиа в вопросе",answerMedia:"Медиа после ответа",type:"Механика вопроса",final:"Финальный раунд",finalHint:"Один финальный вопрос с темой, которую выбирает ведущий.",finalTopic:"Тема финала",finalQuestion:"Финальный вопрос",finalAnswer:"Ответ на финал",
  publish:"Опубликовать",unpublish:"Сделать приватной",saveVersion:"Сохранить версию",createPrivate:"Создать приватную игру",rounds:"Раунды",categories:"Категории",delete:"Удалить",maxRounds:"Максимум 5 раундов",maxCategories:"Максимум 7 категорий",maxQuestions:"Максимум 10 вопросов",validation:"В каждом раунде нужна хотя бы одна категория, а в каждой категории — хотя бы один заполненный вопрос."
 };
 const [items,setItems]=useState<ContentItem[]>([]);
 const [title,setTitle]=useState(""); const [description,setDescription]=useState("");
 const [rounds,setRounds]=useState<RoundDraft[]>([blankRound(0,locale)]);
 const [activeRound,setActiveRound]=useState(0); const [activeCategory,setActiveCategory]=useState(0);
 const [finalEnabled,setFinalEnabled]=useState(false); const [finalTitle,setFinalTitle]=useState(""); const [finalQuestion,setFinalQuestion]=useState<QuestionDraft>(blankFinalQuestion());
 const [editingId,setEditingId]=useState<string|null>(null); const [expectedVersion,setExpectedVersion]=useState(1);
 const [busy,setBusy]=useState(false); const [error,setError]=useState("");
 const load=useCallback(async()=>{if(account){const all=await request<ContentItem[]>("/api/v1/content");setItems(all.filter(x=>x.contentTypeId==="jeopardy.board"));}},[account]);
 useEffect(()=>{void load().catch(e=>setError(e instanceof Error?e.message:"Load failed"));},[load]);
 const reset=()=>{setTitle("");setDescription("");setRounds([blankRound(0,locale)]);setActiveRound(0);setActiveCategory(0);setFinalEnabled(false);setFinalTitle("");setFinalQuestion(blankFinalQuestion());setEditingId(null);setExpectedVersion(1);setError("");};
 const edit=async(id:string)=>{setBusy(true);setError("");try{
  const doc=await request<{item:ContentItem;payload:{rounds?:RoundDraft[];categories?:CategoryDraft[];finalRound?:{title:string;question:QuestionDraft}|null}}>("/api/v1/content/"+id);
  setEditingId(id);setExpectedVersion(doc.item.currentVersion);setTitle(doc.item.title);setDescription(doc.item.description??"");
  const loaded=doc.payload.rounds??(doc.payload.categories?[{title:en?"Round 1":"Раунд 1",categories:doc.payload.categories}]:[blankRound(0,locale)]);
  setRounds(loaded.map(r=>({...r,categories:r.categories.map(c=>({...c,questions:c.questions.map(q=>({...blankQuestion(q.points),...q,type:q.type??"button",explanation:q.explanation??"",media:q.media??[],answerMedia:q.answerMedia??[]}))}))})));
  setActiveRound(0);setActiveCategory(0);
  if(doc.payload.finalRound){setFinalEnabled(true);setFinalTitle(doc.payload.finalRound.title);setFinalQuestion({...blankQuestion(0),...doc.payload.finalRound.question,type:doc.payload.finalRound.question.type??"button",explanation:doc.payload.finalRound.question.explanation??"",media:doc.payload.finalRound.question.media??[],answerMedia:doc.payload.finalRound.question.answerMedia??[]});}
  else{setFinalEnabled(false);setFinalTitle("");setFinalQuestion(blankFinalQuestion());}
 }catch(e){setError(e instanceof Error?e.message:"Could not load game");}finally{setBusy(false);}};
 useEffect(()=>{if(initialItemId&&items.some(x=>x.id===initialItemId))void edit(initialItemId);},[initialItemId,items.length]);
 const currentRound=rounds[activeRound]??rounds[0]??blankRound(0,locale); const currentCategory=currentRound.categories[activeCategory]??currentRound.categories[0];
 const updateRound=(ri:number,patch:Partial<RoundDraft>)=>setRounds(v=>v.map((r,i)=>i===ri?{...r,...patch}:r));
 const updateCategory=(ri:number,ci:number,patch:Partial<CategoryDraft>)=>setRounds(v=>v.map((r,i)=>i===ri?{...r,categories:r.categories.map((c,j)=>j===ci?{...c,...patch}:c)}:r));
 const updateQuestion=(ri:number,ci:number,qi:number,patch:Partial<QuestionDraft>)=>setRounds(v=>v.map((r,i)=>i===ri?{...r,categories:r.categories.map((c,j)=>j===ci?{...c,questions:c.questions.map((q,k)=>k===qi?{...q,...patch}:q)}:c)}:r));
 const totalQuestions=useMemo(()=>rounds.reduce((n,r)=>n+r.categories.reduce((m,c)=>m+c.questions.length,0),0)+(finalEnabled?1:0),[rounds,finalEnabled]);
 const validQuestion=(q:QuestionDraft)=>q.prompt.trim()&&q.answer.trim()&&q.points>=1&&q.points<=100000;
 const save=async()=>{
  if(!title.trim()){setError(en?"Enter a game title.":"Укажи название игры.");return;}
  if(rounds.length<1||rounds.length>5||rounds.some(r=>!r.title.trim()||r.categories.length<1||r.categories.length>7||r.categories.some(c=>!c.title.trim()||c.questions.length<1||c.questions.length>10||c.questions.some(q=>!validQuestion(q))))||(finalEnabled&&(!finalTitle.trim()||!validQuestion(finalQuestion)))){
   setError(t.validation);return;
  }
  const payload={title:title.trim(),description:description.trim()||null,payload:{
   rounds:rounds.map(r=>({...r,title:r.title.trim(),categories:r.categories.map(c=>({...c,title:c.title.trim(),questions:c.questions.map(q=>({...q,prompt:q.prompt.trim(),answer:q.answer.trim(),explanation:q.explanation.trim()||null}))}))})),
   finalRound:finalEnabled?{title:finalTitle.trim(),question:{...finalQuestion,prompt:finalQuestion.prompt.trim(),answer:finalQuestion.answer.trim(),explanation:finalQuestion.explanation.trim()||null}}:null
  }};
  setBusy(true);setError("");try{
   if(editingId)await request("/api/v1/content/"+editingId,{method:"PUT",body:JSON.stringify({...payload,expectedVersion})});
   else await request("/api/v1/content",{method:"POST",body:JSON.stringify({contentTypeId:"jeopardy.board",...payload})});
   reset();await load();
  }catch(e){setError(e instanceof Error?e.message:(en?"Could not save game.":"Ошибка сохранения"));}finally{setBusy(false);}
 };
 const togglePublication=async(item:ContentItem)=>{setBusy(true);setError("");try{await request("/api/v1/content/"+item.id+(item.status.toLowerCase()==="published"?"/unpublish":"/publish"),{method:"POST",body:item.status.toLowerCase()==="published"?undefined:JSON.stringify({visibility:"public"})});await load();}catch(e){setError(e instanceof Error?e.message:"Could not update publication");}finally{setBusy(false);}};
 if(!account)return <main className="studio-wrap"><button className="back-link" onClick={onBack}><ArrowLeft size={16}/>{t.back}</button><section className="studio-login"><h2>{t.needAccount}</h2><p>{t.accountHint}</p></section></main>;
 const current=items.find(x=>x.id===editingId);
 const renderQuestion=(q:QuestionDraft,update:(patch:Partial<QuestionDraft>)=>void,heading:string,onDelete?:()=>void)=> <article className="j2-question-card" key={heading}>
  <div className="j2-question-top"><div><span className="eyebrow">{heading}</span><strong>{q.points||"—"} <small>{t.points}</small></strong></div><div className="j2-question-tools">{onDelete&&<button type="button" className="studio-icon-action danger" onClick={onDelete} aria-label={t.delete}><Trash2 size={15}/></button>}<label className="j2-type-field"><span>{t.type}</span><select value={q.type} onChange={e=>update({type:e.target.value as QuestionType})}>{questionTypes.map(type=><option value={type} key={type}>{questionTypeLabel(type,en)}</option>)}</select></label></div></div>
  <div className="j2-question-grid"><label className="field"><span>{t.prompt}</span><textarea rows={2} maxLength={2000} value={q.prompt} onChange={e=>update({prompt:e.target.value})} placeholder={en?"Write the clue or question…":"Напиши текст вопроса или подсказку…"}/></label><label className="field j2-points"><span>{t.points}</span><input type="number" min={1} max={100000} step={50} value={q.points} onChange={e=>update({points:Number(e.target.value)})}/></label></div>
  <label className="field"><span>{t.answer}</span><input value={q.answer} maxLength={1000} onChange={e=>update({answer:e.target.value})} placeholder={en?"Answer":"Ответ"}/></label>
  <label className="field"><span>{t.explanation}</span><textarea rows={2} maxLength={2000} value={q.explanation} onChange={e=>update({explanation:e.target.value})} placeholder={en?"Optional explanation…":"Дополнительная информация…"}/></label>
  <div className="j2-media-grid"><div><span className="j2-media-label">{t.questionMedia}</span><MediaAssetPicker value={q.media} maxFiles={10} disabled={busy} locale={locale} onChange={media=>update({media})}/></div><div><span className="j2-media-label">{t.answerMedia}</span><MediaAssetPicker value={q.answerMedia} maxFiles={10} disabled={busy} locale={locale} onChange={answerMedia=>update({answerMedia})}/></div></div>
 </article>;
 return <main className="studio-wrap jeopardy-studio-wrap j2-studio">
  <button className="back-link" onClick={()=>{reset();onBack();}}><ArrowLeft size={16}/> {t.back}</button>
  <header className="studio-heading"><div><div className="eyebrow">{t.builder}</div><h1>{t.heading} <em>{t.headingEm}</em></h1><p>{t.intro}</p></div><div className="j2-summary"><span><Layers3 size={15}/>{rounds.length} {t.rounds.toLowerCase()}</span><span><Sparkles size={15}/>{totalQuestions} {en?"questions":"вопросов"}</span></div></header>
  <section className="studio-editor studio-editor-single j2-editor">
   <div className="editor-title"><div><div className="eyebrow">{editingId?t.editing:t.newGame}</div><h2>{editingId?t.editBoard:t.createBoard}</h2></div><span className="private-pill">{current?.status.toLowerCase()==="published"?t.published:t.private}</span></div>
   <div className="j2-meta-grid"><label className="field"><span>{t.name}</span><input value={title} onChange={e=>setTitle(e.target.value)} maxLength={100} placeholder={t.namePlaceholder}/></label><label className="field"><span>{t.description}</span><input value={description} onChange={e=>setDescription(e.target.value)} maxLength={1000} placeholder={t.descriptionPlaceholder}/></label></div>
   <div className="j2-round-nav"><div className="j2-round-tabs" role="tablist" aria-label={t.rounds}>{rounds.map((round,i)=><button type="button" role="tab" aria-selected={activeRound===i} className={activeRound===i?"active":""} key={i} onClick={()=>{setActiveRound(i);setActiveCategory(0);}}><span>{round.title||((en?"Round ":"Раунд ")+(i+1))}</span><small>{i+1}</small></button>)}</div><button type="button" className="button secondary j2-add-round" disabled={rounds.length>=5} onClick={()=>{setRounds(v=>[...v,blankRound(v.length,locale)]);setActiveRound(rounds.length);setActiveCategory(0);}}><Plus size={15}/>{t.addRound}</button></div>
   <div className="j2-round-heading"><label className="field"><span>{t.rounds.slice(0,-1)} {activeRound+1}</span><input value={currentRound?.title??""} onChange={e=>updateRound(activeRound,{title:e.target.value})} maxLength={80}/></label>{rounds.length>1&&<button className="studio-icon-action danger" disabled={busy} onClick={()=>{setRounds(v=>v.filter((_,i)=>i!==activeRound));setActiveRound(Math.max(0,activeRound-1));setActiveCategory(0);}} aria-label={t.delete}><Trash2 size={16}/></button>}</div>
   <div className="j2-category-nav"><div className="j2-category-tabs">{currentRound?.categories.map((category,i)=><button type="button" key={i} className={activeCategory===i?"active":""} onClick={()=>setActiveCategory(i)}>{category.title||((en?"Category ":"Категория ")+(i+1))}</button>)}</div><button type="button" className="j2-add-category" disabled={(currentRound?.categories.length??0)>=7} onClick={()=>{const count=currentRound.categories.length;updateRound(activeRound,{categories:[...currentRound.categories,blankCategory(count,locale)]});setActiveCategory(count);}}><Plus size={14}/>{t.addCategory}</button></div>
   {currentCategory&&<section className="j2-category-panel"><div className="j2-category-heading"><label className="field"><span>{t.category} {activeCategory+1}</span><input value={currentCategory.title} onChange={e=>updateCategory(activeRound,activeCategory,{title:e.target.value})} maxLength={80}/></label><div className="j2-category-actions"><small>{currentCategory.questions.length}/10</small>{currentRound.categories.length>1&&<button className="studio-icon-action danger" onClick={()=>{updateRound(activeRound,{categories:currentRound.categories.filter((_,i)=>i!==activeCategory)});setActiveCategory(Math.max(0,activeCategory-1));}} aria-label={t.delete}><Trash2 size={15}/></button>}</div></div>
    {currentCategory.questions.map((q,qi)=>renderQuestion(q,patch=>updateQuestion(activeRound,activeCategory,qi,patch),(en?"QUESTION ":"ВОПРОС ")+(qi+1),currentCategory.questions.length>1?()=>updateCategory(activeRound,activeCategory,{questions:currentCategory.questions.filter((_,i)=>i!==qi)}):undefined))}
    <button type="button" className="button secondary j2-add-question" disabled={currentCategory.questions.length>=10} onClick={()=>updateCategory(activeRound,activeCategory,{questions:[...currentCategory.questions,blankQuestion((currentCategory.questions.length+1)*100)]})}><Plus size={15}/>{t.addQuestion}</button>
   </section>}
   <section className="j2-final-card"><div className="j2-final-head"><div className="j2-final-icon"><Trophy size={18}/></div><div><strong>{t.final}</strong><p>{t.finalHint}</p></div><label className="j2-switch"><input type="checkbox" checked={finalEnabled} onChange={e=>setFinalEnabled(e.target.checked)}/><span/></label></div>
    {finalEnabled&&<div className="j2-final-fields"><label className="field"><span>{t.finalTopic}</span><input value={finalTitle} onChange={e=>setFinalTitle(e.target.value)} maxLength={80} placeholder={en?"Choose the final topic":"Тема финального раунда"}/></label>{renderQuestion(finalQuestion,patch=>setFinalQuestion(q=>({...q,...patch})),t.finalQuestion)}</div>}
   </section>
   {error&&<div className="inline-error"><X size={15}/>{error}</div>}
   <footer className="editor-footer"><span>{rounds.length}/5 {t.rounds.toLowerCase()} · {totalQuestions} {en?"questions":"вопросов"}</span><div>{editingId&&<button className="button secondary" disabled={busy} onClick={()=>void togglePublication(current!)}>{current?.status.toLowerCase()==="published"?t.unpublish:t.publish}</button>}<button className="button primary" disabled={busy||current?.status.toLowerCase()==="published"} onClick={()=>void save()}>{busy?<LoaderCircle className="spin" size={16}/>:<Check size={16}/>} {editingId?t.saveVersion:t.createPrivate}</button></div></footer>
  </section>
 </main>;
}
