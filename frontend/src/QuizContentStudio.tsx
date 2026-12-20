import { useCallback, useEffect, useState } from "react";
import { ArrowLeft, Check, FileText, LoaderCircle, LockKeyhole, Plus, X } from "lucide-react";
import type { Account, ContentItem, QuizMediaContent, QuizQuestionContent } from "./ui-models";
import MediaAssetPicker from "./MediaAssetPicker";

const request = async <T,>(path:string, init?:RequestInit):Promise<T> => {
  const response = await fetch(path,{...init,credentials:"include",headers:{"Content-Type":"application/json",...init?.headers}});
  if(!response.ok){let message="Ошибка сохранения";try{const body=await response.json();message=body.title??body.error??message;}catch{}throw new Error(message);}
  return response.json() as Promise<T>;
};
type QuestionDraft = {prompt:string;options:{id:string;text:string}[];answerMode:"single"|"multiple";correctOptionIds:string[];explanation:string;media:QuizMediaContent[]};
const blankQuestion = ():QuestionDraft => ({prompt:"",options:[{id:"a",text:""},{id:"b",text:""},{id:"c",text:""},{id:"d",text:""}],answerMode:"single",correctOptionIds:["a"],explanation:"",media:[]});

export default function QuizContentStudio({account,onBack,initialItemId}:{account:Account|null;onBack:()=>void;initialItemId?:string|null}) {
  const [items,setItems]=useState<ContentItem[]>([]);
  const [title,setTitle]=useState("");
  const [description,setDescription]=useState("");
  const [questions,setQuestions]=useState<QuestionDraft[]>([blankQuestion()]);
  const [editingId,setEditingId]=useState<string|null>(null);
  const [expectedVersion,setExpectedVersion]=useState(1);
  const [busy,setBusy]=useState(false);
  const [error,setError]=useState("");
  const load=useCallback(async()=>{if(account){const all=await request<ContentItem[]>("/api/v1/content");setItems(all.filter(x=>x.contentTypeId==="quiz.questions"));}},[account]);
  useEffect(()=>{void load().catch(e=>setError(e instanceof Error?e.message:"Ошибка загрузки"));},[load]);
  const reset=()=>{setTitle("");setDescription("");setQuestions([blankQuestion()]);setEditingId(null);setExpectedVersion(1);setError("");};
  const edit=async(id:string)=>{
    setBusy(true);setError("");
    try{
      const doc=await request<{item:ContentItem;payload:{questions:QuizQuestionContent[]}}>("/api/v1/content/"+id);
      setEditingId(id);setExpectedVersion(doc.item.currentVersion);setTitle(doc.item.title);setDescription(doc.item.description??"");
      setQuestions(doc.payload.questions.map(q=>({...q,answerMode:q.answerMode==="multiple"?"multiple":"single",correctOptionIds:q.correctOptionIds?.length?q.correctOptionIds:q.correctOptionId?[q.correctOptionId]:[],explanation:q.explanation??"",media:q.media??[]})));
    }catch(e){setError(e instanceof Error?e.message:"Ошибка загрузки");}finally{setBusy(false);}
  };
  const update=(index:number,patch:Partial<QuestionDraft>)=>setQuestions(current=>current.map((q,i)=>i===index?{...q,...patch}:q));
  useEffect(()=>{if(initialItemId&&items.some(item=>item.id===initialItemId))void edit(initialItemId);},[initialItemId,items]);
  const selectedItem=items.find(item=>item.id===editingId);
  const isPublished=selectedItem?.status.toLowerCase()==="published";
  const togglePublication=async()=>{
    if(!editingId)return;
    setBusy(true);setError("");
    try{
      await request("/api/v1/content/"+editingId+(isPublished?"/unpublish":"/publish"),{
        method:"POST",body:isPublished?undefined:JSON.stringify({visibility:"public"})
      });
      await load();
    }catch(e){setError(e instanceof Error?e.message:"Не удалось изменить публикацию");}
    finally{setBusy(false);}
  };

  const save=async()=>{
    if(!title.trim()){setError("Добавь название квиза.");return;}
    if(!questions.length||questions.some(q=>!q.prompt.trim()||q.options.filter(o=>o.text.trim()).length<2||!q.correctOptionIds.length||!q.correctOptionIds.every(id=>q.options.some(o=>o.id===id&&o.text.trim()))||(q.answerMode==="single"&&q.correctOptionIds.length!==1))){setError("У каждого вопроса должно быть минимум два варианта и выбран правильный ответ.");return;}
    const payload={title:title.trim(),description:description.trim()||null,payload:{questions:questions.map(q=>({...q,prompt:q.prompt.trim(),options:q.options.filter(o=>o.text.trim()),correctOptionIds:q.correctOptionIds,correctOptionId:q.correctOptionIds[0],explanation:q.explanation.trim()||null}))}};
    setBusy(true);setError("");
    try{
      if(editingId)await request("/api/v1/content/"+editingId,{method:"PUT",body:JSON.stringify({...payload,expectedVersion})});
      else await request("/api/v1/content",{method:"POST",body:JSON.stringify({contentTypeId:"quiz.questions",...payload})});
      reset();await load();
    }catch(e){setError(e instanceof Error?e.message:"Ошибка сохранения");}finally{setBusy(false);}
  };
  return <main className="studio-wrap quiz-studio-wrap">
    <button className="back-link" onClick={onBack}><ArrowLeft size={16}/> Назад в Studio</button>
    <div className="studio-heading"><div><div className="eyebrow">QUIZ BUILDER</div><h1>Конструктор <em>квизов.</em></h1><p>Собирай собственные викторины: вопросы, варианты ответа, правильный ответ и пояснение.</p></div></div>
    {!account?<section className="studio-login"><LockKeyhole size={24}/><h2>Нужен аккаунт OkParty</h2><p>Сохранять собственные квизы можно после входа.</p></section>:
    <div className="studio-grid"><section className="studio-editor">
      <div className="editor-title"><div><div className="eyebrow">{editingId?"РЕДАКТИРОВАНИЕ":"НОВЫЙ КВИЗ"}</div><h2>{editingId?"Изменить квиз":"Создать квиз"}</h2></div><span className="private-pill"><LockKeyhole size={12}/> {isPublished?"Опубликован":"Приватный"}</span></div>
      <label className="field"><span>НАЗВАНИЕ</span><input value={title} onChange={e=>setTitle(e.target.value)} placeholder="Например, Большой киноквиз" maxLength={100}/></label>
      <label className="field"><span>ОПИСАНИЕ</span><input value={description} onChange={e=>setDescription(e.target.value)} placeholder="О чём этот квиз?" maxLength={1000}/></label>
      <div className="quiz-question-builder"><div className="quiz-builder-heading"><strong>Вопросы</strong><span>{questions.length} / 500</span></div>
        {questions.map((q,index)=><article className="quiz-builder-question" key={index}>
          <div className="quiz-builder-question-head"><strong>Вопрос {index+1}</strong>{questions.length>1&&<button type="button" onClick={()=>setQuestions(current=>current.filter((_,i)=>i!==index))}><X size={15}/></button>}</div>
          <label className="field"><span>ТЕКСТ ВОПРОСА</span><textarea rows={1} maxLength={1000} value={q.prompt} onChange={e=>update(index,{prompt:e.target.value})} placeholder="Напиши вопрос…"/></label>
          <div className="quiz-builder-options"><div className="quiz-answer-mode"><span className="eyebrow">ТИП ОТВЕТА</span><div><button type="button" className={q.answerMode==="single"?"active":""} onClick={()=>update(index,{answerMode:"single",correctOptionIds:q.correctOptionIds.slice(0,1)})}>Один вариант</button><button type="button" className={q.answerMode==="multiple"?"active":""} onClick={()=>update(index,{answerMode:"multiple",correctOptionIds:q.correctOptionIds.slice(0,1)})}>Несколько вариантов</button></div></div><div className="eyebrow">ВАРИАНТЫ · {q.answerMode==="multiple"?"ОТМЕТЬ ВСЕ ПРАВИЛЬНЫЕ":"ОТМЕТЬ ПРАВИЛЬНЫЙ"}</div>{q.options.map((option,optionIndex)=><label className="quiz-builder-option" key={option.id}><input type={q.answerMode==="multiple"?"checkbox":"radio"} name={"correct-"+index} checked={q.correctOptionIds.includes(option.id)} onChange={()=>update(index,{correctOptionIds:q.answerMode==="multiple"?(q.correctOptionIds.includes(option.id)?q.correctOptionIds.filter(id=>id!==option.id):[...q.correctOptionIds,option.id]):[option.id]})}/><span>{String.fromCharCode(65+optionIndex)}</span><input maxLength={300} value={option.text} onChange={e=>update(index,{options:q.options.map(o=>o.id===option.id?{...o,text:e.target.value}:o)})} placeholder={"Вариант "+(optionIndex+1)}/></label>)}</div>
          <MediaAssetPicker value={q.media} disabled={busy} onChange={media=>update(index,{media})}/>
          <label className="field"><span>ПОЯСНЕНИЕ · НЕОБЯЗАТЕЛЬНО</span><input maxLength={1000} value={q.explanation} onChange={e=>update(index,{explanation:e.target.value})} placeholder="Интересный факт после ответа"/></label>
        </article>)}
        <button className="button secondary wide" disabled={questions.length>=500} onClick={()=>setQuestions(current=>[...current,blankQuestion()])}><Plus size={16}/> Добавить вопрос</button>
      </div>
      <div className="editor-footer"><span>{questions.length} вопросов</span><div>{editingId&&<button className="button secondary" onClick={reset}>Отмена</button>}{editingId&&<button className="button secondary" disabled={busy} onClick={()=>void togglePublication()}>{isPublished?"Снять публикацию":"Опубликовать"}</button>}<button className="button primary" disabled={busy||isPublished} onClick={()=>void save()}>{busy?<LoaderCircle className="spin" size={16}/>:<Check size={16}/>} {editingId?"Сохранить версию":"Создать квиз"}</button></div></div>{isPublished&&<p className="editor-hint">Опубликованная версия доступна в общем каталоге. Чтобы изменить содержимое, сначала сними публикацию.</p>}
      {error&&<div className="inline-error"><X size={15}/>{error}</div>}
    </section></div>}
  </main>;
}
