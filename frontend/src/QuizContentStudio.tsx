import { useCallback, useEffect, useState } from "react";
import { ArrowLeft, Check, FileText, LoaderCircle, LockKeyhole, Plus, X } from "lucide-react";
import type { Account, ContentItem, QuizMediaContent, QuizQuestionContent } from "./ui-models";

const request = async <T,>(path:string, init?:RequestInit):Promise<T> => {
  const response = await fetch(path,{...init,credentials:"include",headers:{"Content-Type":"application/json",...init?.headers}});
  if(!response.ok){let message="Ошибка сохранения";try{const body=await response.json();message=body.title??body.error??message;}catch{}throw new Error(message);}
  return response.json() as Promise<T>;
};
type QuestionDraft = {prompt:string;options:{id:string;text:string}[];correctOptionId:string;explanation:string;media:QuizMediaContent[]};
const blankQuestion = ():QuestionDraft => ({prompt:"",options:[{id:"a",text:""},{id:"b",text:""},{id:"c",text:""},{id:"d",text:""}],correctOptionId:"a",explanation:"",media:[]});

export default function QuizContentStudio({account,onBack}:{account:Account|null;onBack:()=>void}) {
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
      setQuestions(doc.payload.questions.map(q=>({...q,explanation:q.explanation??"",media:q.media??[]})));
    }catch(e){setError(e instanceof Error?e.message:"Ошибка загрузки");}finally{setBusy(false);}
  };
  const update=(index:number,patch:Partial<QuestionDraft>)=>setQuestions(current=>current.map((q,i)=>i===index?{...q,...patch}:q));
  const uploadMedia=async(index:number,file:File)=>{
    if(file.size>100*1024*1024){setError("Файл больше 100 МБ.");return;}
    setBusy(true);setError("");
    try{
      const form=new FormData();form.append("file",file);
      const response=await fetch("/api/v1/media",{method:"POST",credentials:"include",body:form});
      if(!response.ok){let message="Не удалось загрузить медиа";try{const body=await response.json();message=body.error??message;}catch{}throw new Error(message);}
      const asset=await response.json() as {id:string;fileName:string;contentType:string};
      setQuestions(current=>current.map((q,i)=>i===index?{...q,media:[...q.media,{mediaAssetId:asset.id,fileName:asset.fileName,contentType:asset.contentType,altText:""}]}:q));
    }catch(e){setError(e instanceof Error?e.message:"Ошибка загрузки медиа");}finally{setBusy(false);}
  };
  const removeMedia=(index:number,assetId:string)=>setQuestions(current=>current.map((q,i)=>i===index?{...q,media:q.media.filter(x=>x.mediaAssetId!==assetId)}:q));
  const save=async()=>{
    if(!title.trim()){setError("Добавь название квиза.");return;}
    if(!questions.length||questions.some(q=>!q.prompt.trim()||q.options.filter(o=>o.text.trim()).length<2||!q.options.some(o=>o.id===q.correctOptionId&&o.text.trim()))){setError("У каждого вопроса должно быть минимум два варианта и выбран правильный ответ.");return;}
    const payload={title:title.trim(),description:description.trim()||null,payload:{questions:questions.map(q=>({...q,prompt:q.prompt.trim(),options:q.options.filter(o=>o.text.trim()),explanation:q.explanation.trim()||null}))}};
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
      <div className="editor-title"><div><div className="eyebrow">{editingId?"РЕДАКТИРОВАНИЕ":"НОВЫЙ КВИЗ"}</div><h2>{editingId?"Изменить квиз":"Создать квиз"}</h2></div><span className="private-pill"><LockKeyhole size={12}/> Приватный</span></div>
      <label className="field"><span>НАЗВАНИЕ</span><input value={title} onChange={e=>setTitle(e.target.value)} placeholder="Например, Большой киноквиз" maxLength={100}/></label>
      <label className="field"><span>ОПИСАНИЕ</span><input value={description} onChange={e=>setDescription(e.target.value)} placeholder="О чём этот квиз?" maxLength={1000}/></label>
      <div className="quiz-question-builder"><div className="quiz-builder-heading"><strong>Вопросы</strong><span>{questions.length} / 500</span></div>
        {questions.map((q,index)=><article className="quiz-builder-question" key={index}>
          <div className="quiz-builder-question-head"><strong>Вопрос {index+1}</strong>{questions.length>1&&<button type="button" onClick={()=>setQuestions(current=>current.filter((_,i)=>i!==index))}><X size={15}/></button>}</div>
          <label className="field"><span>ТЕКСТ ВОПРОСА</span><textarea rows={2} maxLength={1000} value={q.prompt} onChange={e=>update(index,{prompt:e.target.value})} placeholder="Напиши вопрос…"/></label>
          <div className="quiz-builder-options"><div className="eyebrow">ВАРИАНТЫ · ОТМЕТЬ ПРАВИЛЬНЫЙ</div>{q.options.map((option,optionIndex)=><label className="quiz-builder-option" key={option.id}><input type="radio" name={"correct-"+index} checked={q.correctOptionId===option.id} onChange={()=>update(index,{correctOptionId:option.id})}/><span>{String.fromCharCode(65+optionIndex)}</span><input maxLength={300} value={option.text} onChange={e=>update(index,{options:q.options.map(o=>o.id===option.id?{...o,text:e.target.value}:o)})} placeholder={"Вариант "+(optionIndex+1)}/></label>)}</div>
          <div className="quiz-media-editor"><div className="eyebrow">МЕДИА К ВОПРОСУ</div><label className="button secondary quiz-media-upload"><Plus size={15}/> Добавить фото, GIF, видео или аудио<input type="file" accept="image/jpeg,image/png,image/gif,image/webp,video/mp4,video/webm,audio/mpeg,audio/wav,audio/ogg,audio/mp4" disabled={busy} onChange={e=>{const file=e.target.files?.[0];if(file)void uploadMedia(index,file);e.currentTarget.value="";}} hidden/></label>{q.media.map(asset=><div className="quiz-media-asset" key={asset.mediaAssetId}><span>{asset.contentType.startsWith("image/")?"Изображение":asset.contentType.startsWith("video/")?"Видео":"Аудио"}</span><strong>{asset.fileName}</strong><button type="button" onClick={()=>removeMedia(index,asset.mediaAssetId)} aria-label="Удалить медиа"><X size={14}/></button></div>)}</div>
          <label className="field"><span>ПОЯСНЕНИЕ · НЕОБЯЗАТЕЛЬНО</span><input maxLength={1000} value={q.explanation} onChange={e=>update(index,{explanation:e.target.value})} placeholder="Интересный факт после ответа"/></label>
        </article>)}
        <button className="button secondary wide" disabled={questions.length>=500} onClick={()=>setQuestions(current=>[...current,blankQuestion()])}><Plus size={16}/> Добавить вопрос</button>
      </div>
      <div className="editor-footer"><span>{questions.length} вопросов</span><div>{editingId&&<button className="button secondary" onClick={reset}>Отмена</button>}<button className="button primary" disabled={busy} onClick={()=>void save()}>{busy?<LoaderCircle className="spin" size={16}/>:<Check size={16}/>} {editingId?"Сохранить версию":"Создать квиз"}</button></div></div>
      {error&&<div className="inline-error"><X size={15}/>{error}</div>}
    </section><aside className="studio-list"><div className="eyebrow">ТВОИ КВИЗЫ</div><h2>Моя коллекция <span>{items.length}</span></h2>{items.length?items.map(item=><button className={editingId===item.id?"pack-row selected":"pack-row"} key={item.id} onClick={()=>void edit(item.id)}><span className="pack-icon"><FileText size={17}/></span><span className="pack-copy"><strong>{item.title}</strong><small>quiz.questions · v{item.currentVersion}</small></span><LockKeyhole size={13}/></button>):<div className="empty-packs"><FileText size={24}/><p>Пока нет квизов. Создай первый!</p></div>}</aside></div>}
  </main>;
}
