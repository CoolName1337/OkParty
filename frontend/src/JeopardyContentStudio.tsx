import { useCallback, useEffect, useState } from "react";
import { ArrowLeft, Check, LoaderCircle, Plus, Trash2, X } from "lucide-react";
import type { Account, ContentItem, MediaAssetReference } from "./ui-models";
import MediaAssetPicker from "./MediaAssetPicker";

type QuestionDraft = { points:number; prompt:string; answer:string; explanation:string; media:MediaAssetReference[] };
type CategoryDraft = { title:string; questions:QuestionDraft[] };
const blankQuestion=(points:number):QuestionDraft=>({points,prompt:"",answer:"",explanation:"",media:[]});
const blankCategory=(index:number,locale:"ru"|"en"="ru"):CategoryDraft=>({title:(locale==="en"?"Category ":"Категория ")+(index+1),questions:[200,400,600,800,1000].map(blankQuestion)});
const request=async<T,>(path:string,init?:RequestInit):Promise<T>=>{
 const response=await fetch(path,{...init,credentials:"include",headers:{"Content-Type":"application/json",...init?.headers}});
 if(!response.ok){let message="Не удалось сохранить табло";try{const body=await response.json();message=body.title??body.error??message;}catch{}throw new Error(message);}
 return response.json() as Promise<T>;
};
export default function JeopardyContentStudio({account,onBack,initialItemId,locale}:{account:Account|null;onBack:()=>void;initialItemId?:string|null;locale:"ru"|"en"}){
 const en=locale==="en";
 const t=en?{back:"Back to Studio",needAccount:"A OkParty account is required",accountHint:"Sign in to save your own boards.",builder:"JEOPARDY BUILDER",heading:"Build your own",headingEm:"Jeopardy game.",intro:"Create a board with categories, questions, point values and media. Answers stay hidden from players until the host reveals them.",editing:"EDITING",newGame:"NEW GAME",editBoard:"Edit board",createBoard:"Create board",published:"Published",private:"Private",name:"TITLE",namePlaceholder:"For example, The Big Music Battle",description:"DESCRIPTION",descriptionPlaceholder:"Briefly describe your game",categories:"Categories",addCategory:"Add category",category:"CATEGORY",deleteCategory:"Delete category",question:"Question",points:"Points",deleteQuestion:"Delete question",prompt:"QUESTION",promptPlaceholder:"Question text…",answer:"CORRECT ANSWER · HOST ONLY",answerPlaceholder:"Answer",explanation:"EXPLANATION · OPTIONAL",explanationPlaceholder:"Additional information",addQuestion:"Add question",categoryCount:(n:number)=>`${n} categories`,questionCount:(n:number)=>`${n} questions`,unpublish:"Make private",publish:"Publish",saveVersion:"Save new version",createPrivate:"Create private board"}:{back:"Назад в Studio",needAccount:"Нужен аккаунт OkParty",accountHint:"Сохранять собственные табло можно после входа.",builder:"JEOPARDY BUILDER",heading:"Конструктор",headingEm:"«Своей игры».",intro:"Создай табло с категориями, вопросами, стоимостью и медиа. Ответы будут скрыты от игроков до раскрытия ведущим.",editing:"РЕДАКТИРОВАНИЕ",newGame:"НОВАЯ ИГРА",editBoard:"Изменить табло",createBoard:"Создать табло",published:"Опубликовано",private:"Приватное",name:"НАЗВАНИЕ",namePlaceholder:"Например, Большая музыкальная битва",description:"ОПИСАНИЕ",descriptionPlaceholder:"Кратко опиши свою игру",categories:"Категории",addCategory:"Добавить категорию",category:"КАТЕГОРИЯ",deleteCategory:"Удалить категорию",question:"Вопрос",points:"Очки",deleteQuestion:"Удалить вопрос",prompt:"ВОПРОС",promptPlaceholder:"Текст вопроса…",answer:"ПРАВИЛЬНЫЙ ОТВЕТ · ВИДЕН ВЕДУЩЕМУ",answerPlaceholder:"Ответ",explanation:"ПОЯСНЕНИЕ · НЕОБЯЗАТЕЛЬНО",explanationPlaceholder:"Дополнительная информация",addQuestion:"Добавить вопрос",categoryCount:(n:number)=>`${n} категорий`,questionCount:(n:number)=>`${n} вопросов`,unpublish:"Сделать приватным",publish:"Опубликовать",saveVersion:"Сохранить версию",createPrivate:"Создать приватное табло"};
 const [items,setItems]=useState<ContentItem[]>([]);
 const [title,setTitle]=useState(""); const [description,setDescription]=useState("");
 const [categories,setCategories]=useState<CategoryDraft[]>([blankCategory(0,locale),blankCategory(1,locale)]);
 const [editingId,setEditingId]=useState<string|null>(null); const [expectedVersion,setExpectedVersion]=useState(1);
 const [busy,setBusy]=useState(false); const [error,setError]=useState("");
 const load=useCallback(async()=>{if(account){const all=await request<ContentItem[]>("/api/v1/content");setItems(all.filter(x=>x.contentTypeId==="jeopardy.board"));}},[account]);
 useEffect(()=>{void load().catch(e=>setError(e instanceof Error?e.message:(en?"Could not load board.":"Ошибка загрузки")));},[load]);
 const reset=()=>{setTitle("");setDescription("");setCategories([blankCategory(0,locale),blankCategory(1,locale)]);setEditingId(null);setExpectedVersion(1);setError("");};
 const edit=async(id:string)=>{setBusy(true);setError("");try{
  const doc=await request<{item:ContentItem;payload:{categories:{title:string;questions:{points:number;prompt:string;answer:string;explanation?:string|null;media?:MediaAssetReference[]}[]}[]}}>("/api/v1/content/"+id);
  setEditingId(id);setExpectedVersion(doc.item.currentVersion);setTitle(doc.item.title);setDescription(doc.item.description??"");
  setCategories(doc.payload.categories.map(c=>({title:c.title,questions:c.questions.map(q=>({...q,explanation:q.explanation??"",media:q.media??[]}))})));
 }catch(e){setError(e instanceof Error?e.message:"Ошибка загрузки");}finally{setBusy(false);}};
 useEffect(()=>{if(initialItemId&&items.some(x=>x.id===initialItemId))void edit(initialItemId);},[initialItemId,items.length]);
 const updateCategory=(index:number,patch:Partial<CategoryDraft>)=>setCategories(v=>v.map((c,i)=>i===index?{...c,...patch}:c));
 const updateQuestion=(ci:number,qi:number,patch:Partial<QuestionDraft>)=>setCategories(v=>v.map((c,i)=>i===ci?{...c,questions:c.questions.map((q,j)=>j===qi?{...q,...patch}:q)}:c));
 const save=async()=>{
  if(!title.trim()){setError(en?"Enter a game title.":"Укажи название игры.");return;}
  if(categories.some(c=>!c.title.trim()||c.questions.length<3||c.questions.length>6||c.questions.some(q=>!q.prompt.trim()||!q.answer.trim()||q.points<100||q.points>10000))){setError(en?"Each category needs 3–6 completed questions with valid point values.":"В каждой категории нужно 3–6 заполненных вопросов с корректной стоимостью.");return;}
  const payload={title:title.trim(),description:description.trim()||null,payload:{categories:categories.map(c=>({...c,title:c.title.trim(),questions:c.questions.map(q=>({...q,prompt:q.prompt.trim(),answer:q.answer.trim(),explanation:q.explanation.trim()||null}))}))}};
  setBusy(true);setError("");try{
   if(editingId)await request("/api/v1/content/"+editingId,{method:"PUT",body:JSON.stringify({...payload,expectedVersion})});
   else await request("/api/v1/content",{method:"POST",body:JSON.stringify({contentTypeId:"jeopardy.board",...payload})});
   reset();await load();
  }catch(e){setError(e instanceof Error?e.message:(en?"Could not save board.":"Ошибка сохранения"));}finally{setBusy(false);}
 };
 const togglePublication=async(item:ContentItem)=>{setBusy(true);setError("");try{await request("/api/v1/content/"+item.id+(item.status.toLowerCase()==="published"?"/unpublish":"/publish"),{method:"POST",body:item.status.toLowerCase()==="published"?undefined:JSON.stringify({visibility:"public"})});await load();}catch(e){setError(e instanceof Error?e.message:(en?"Could not update publication.":"Ошибка публикации"));}finally{setBusy(false);}};
 if(!account)return <main className="studio-wrap"><button className="back-link" onClick={onBack}><ArrowLeft size={16}/> {t.back}</button><section className="studio-login"><h2>{t.needAccount}</h2><p>{t.accountHint}</p></section></main>;
 const current=items.find(x=>x.id===editingId);
 return <main className="studio-wrap jeopardy-studio-wrap">
  <button className="back-link" onClick={()=>{reset();onBack();}}><ArrowLeft size={16}/> {t.back}</button>
  <header className="studio-heading"><div><div className="eyebrow">{t.builder}</div><h1>{t.heading} <em>{t.headingEm}</em></h1><p>{t.intro}</p></div></header>
  <section className="studio-editor studio-editor-single">
   <div className="editor-title"><div><div className="eyebrow">{editingId?t.editing:t.newGame}</div><h2>{editingId?t.editBoard:t.createBoard}</h2></div><span className="private-pill">{current?.status.toLowerCase()==="published"?t.published:t.private}</span></div>
   <label className="field"><span>{t.name}</span><input value={title} onChange={e=>setTitle(e.target.value)} maxLength={100} placeholder={t.namePlaceholder}/></label>
   <label className="field"><span>{t.description}</span><input value={description} onChange={e=>setDescription(e.target.value)} maxLength={1000} placeholder={t.descriptionPlaceholder}/></label>
   <div className="jeopardy-builder-toolbar"><strong>{t.categories} · {categories.length}/8</strong><button className="button secondary" disabled={categories.length>=8} onClick={()=>setCategories(v=>[...v,blankCategory(v.length,locale)])}><Plus size={15}/> {t.addCategory}</button></div>
   {categories.map((category,ci)=><article className="jeopardy-category-editor" key={ci}>
    <header><label className="field"><span>{t.category} {ci+1}</span><input value={category.title} maxLength={80} onChange={e=>updateCategory(ci,{title:e.target.value})}/></label><button className="studio-icon-action danger" disabled={categories.length<=2} onClick={()=>setCategories(v=>v.filter((_,i)=>i!==ci))} aria-label={t.deleteCategory}><Trash2 size={16}/></button></header>
    <div className="jeopardy-question-list">{category.questions.map((q,qi)=><section className="jeopardy-question-editor" key={qi}>
     <div className="jeopardy-question-editor-head"><strong>{t.question} {qi+1}</strong><label className="jeopardy-points"><span>{t.points}</span><input type="number" min={100} max={10000} step={100} value={q.points} onChange={e=>updateQuestion(ci,qi,{points:Number(e.target.value)})}/></label><button className="studio-icon-action danger" disabled={category.questions.length<=3} onClick={()=>updateCategory(ci,{questions:category.questions.filter((_,i)=>i!==qi)})} aria-label={t.deleteQuestion}><X size={15}/></button></div>
     <label className="field"><span>{t.prompt}</span><textarea rows={2} maxLength={1000} value={q.prompt} onChange={e=>updateQuestion(ci,qi,{prompt:e.target.value})} placeholder={t.promptPlaceholder}/></label>
     <label className="field"><span>{t.answer}</span><input value={q.answer} maxLength={500} onChange={e=>updateQuestion(ci,qi,{answer:e.target.value})} placeholder={t.answerPlaceholder}/></label>
     <label className="field"><span>{t.explanation}</span><textarea rows={2} maxLength={1000} value={q.explanation} onChange={e=>updateQuestion(ci,qi,{explanation:e.target.value})} placeholder={t.explanationPlaceholder}/></label>
     <MediaAssetPicker value={q.media} maxFiles={10} disabled={busy} locale={locale} onChange={media=>updateQuestion(ci,qi,{media})}/>
    </section>)}</div>
    <button className="button secondary jeopardy-add-question" disabled={category.questions.length>=6} onClick={()=>updateCategory(ci,{questions:[...category.questions,blankQuestion((category.questions.length+1)*200)]})}><Plus size={14}/> {t.addQuestion}</button>
   </article>)}
   {error&&<div className="inline-error"><X size={15}/>{error}</div>}
   <footer className="editor-footer"><span>{t.categoryCount(categories.length)} · {t.questionCount(categories.reduce((n,c)=>n+c.questions.length,0))}</span><div>{editingId&&<button className="button secondary" disabled={busy} onClick={()=>void togglePublication(current!)}>{current?.status.toLowerCase()==="published"?t.unpublish:t.publish}</button>}<button className="button primary" disabled={busy||current?.status.toLowerCase()==="published"} onClick={()=>void save()}>{busy?<LoaderCircle className="spin" size={16}/>:<Check size={16}/>} {editingId?t.saveVersion:t.createPrivate}</button></div></footer>
  </section>

 </main>;
}
