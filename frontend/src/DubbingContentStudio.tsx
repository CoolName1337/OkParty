import { useEffect, useMemo, useRef, useState } from "react";
import { ArrowLeft, Plus, Search, Trash2, X, Play, Clock3 } from "lucide-react";
import type { Account, ContentItem, MediaAssetReference } from "./ui-models";
import MediaAssetPicker from "./MediaAssetPicker";

type LineDraft={id:string;roleId:string;text:string;startMs:number;endMs:number};
type RoleDraft={id:string;name:string};
type SceneDraft={id:string;title:string;video:MediaAssetReference[];roles:RoleDraft[];lines:LineDraft[]};
const id=()=>globalThis.crypto?.randomUUID?.()??Math.random().toString(36).slice(2);
const blankScene=():SceneDraft=>{const roleId=id();return {id:id(),title:"Основная сцена",video:[],roles:[{id:roleId,name:"Персонаж 1"}],lines:[{id:id(),roleId,text:"",startMs:0,endMs:0}]};};
const req=async<T,>(path:string,init?:RequestInit):Promise<T>=>{const r=await fetch(path,{...init,credentials:"include",headers:{"Content-Type":"application/json",...init?.headers}});if(!r.ok){let m="Не удалось сохранить сцену";try{const b=await r.json();m=b.title??b.error??m;}catch{}throw new Error(m);}return r.json() as Promise<T>;};

export default function DubbingContentStudio({account,onBack,initialItemId}:{account:Account|null;onBack:()=>void;initialItemId?:string|null}){
 const [title,setTitle]=useState(""),[description,setDescription]=useState("");
 const [scene,setScene]=useState<SceneDraft>(blankScene),[editingId,setEditingId]=useState<string|null>(null),[version,setVersion]=useState(1);
 const [busy,setBusy]=useState(false),[error,setError]=useState(""),[search,setSearch]=useState(""),[roleFilter,setRoleFilter]=useState("all");
 const [selectedLineId,setSelectedLineId]=useState<string|null>(null),[currentMs,setCurrentMs]=useState(0),[durationMs,setDurationMs]=useState(0);
 const videoRef=useRef<HTMLVideoElement|null>(null);
 const selectedLine=scene.lines.find(x=>x.id===selectedLineId)??scene.lines[0];
 const activeSubtitle=scene.lines.find(x=>x.text.trim()&&currentMs>=x.startMs&&(x.endMs<=x.startMs||currentMs<=x.endMs));
 const filteredLines=useMemo(()=>scene.lines.map((line,index)=>({line,index})).filter(({line})=>
   (roleFilter==="all"||line.roleId===roleFilter)&&(!search.trim()||line.text.toLocaleLowerCase().includes(search.toLocaleLowerCase())||
   (scene.roles.find(r=>r.id===line.roleId)?.name??"").toLocaleLowerCase().includes(search.toLocaleLowerCase()))),[scene.lines,scene.roles,roleFilter,search]);
 const patchLine=(lineId:string,patch:Partial<LineDraft>)=>setScene(s=>({...s,lines:s.lines.map(l=>l.id===lineId?{...l,...patch}:l)}));
 const seek=(ms:number)=>{const player=videoRef.current;if(player){player.currentTime=Math.max(0,ms)/1000;setCurrentMs(Math.max(0,ms));}};
 const edit=async(itemId:string)=>{setBusy(true);try{const doc=await req<{item:ContentItem;payload:{scenes:SceneDraft[]}}>("/api/v1/content/"+itemId);const s=doc.payload.scenes[0];if(!s)throw new Error("В паке не найдена сцена.");setEditingId(itemId);setVersion(doc.item.currentVersion);setTitle(doc.item.title);setDescription(doc.item.description??"");setScene({...s,video:[{mediaAssetId:(s as any).video.mediaAssetId,contentType:"video/mp4",fileName:"Исходное видео"}]});setSelectedLineId(s.lines[0]?.id??null);}catch(e){setError(e instanceof Error?e.message:"Ошибка загрузки");}finally{setBusy(false);}};
 useEffect(()=>{if(initialItemId)void edit(initialItemId);},[initialItemId]);
 const reset=()=>{setTitle("");setDescription("");setScene(blankScene());setEditingId(null);setVersion(1);setError("");setSearch("");setRoleFilter("all");setSelectedLineId(null);setCurrentMs(0);setDurationMs(0);};
 const captureTime=(lineId:string,field:"startMs"|"endMs")=>{const value=Math.max(0,Math.round((videoRef.current?.currentTime??0)*1000));patchLine(lineId,{[field]:value});setSelectedLineId(lineId);};
 const save=async()=>{
  if(!title.trim()){setError("Укажи название сцены.");return;}
  if(!scene.video[0]?.mediaAssetId||!scene.roles.length||!scene.lines.length||scene.lines.some(l=>!l.text.trim()||!scene.roles.some(r=>r.id===l.roleId)||l.endMs<l.startMs)){
   setError("Добавь видео, роли и заполненные реплики. Конец реплики не может быть раньше начала.");return;
  }
  const payload={title:title.trim(),description:description.trim()||null,payload:{scenes:[{id:scene.id,title:scene.title.trim()||"Сцена",video:{mediaAssetId:scene.video[0].mediaAssetId},roles:scene.roles,lines:scene.lines}]}};
  setBusy(true);setError("");try{if(editingId)await req("/api/v1/content/"+editingId,{method:"PUT",body:JSON.stringify({...payload,expectedVersion:version})});else await req("/api/v1/content",{method:"POST",body:JSON.stringify({contentTypeId:"dubbing.scenes",...payload})});reset();}catch(e){setError(e instanceof Error?e.message:"Ошибка сохранения");}finally{setBusy(false);}
 };
 if(!account)return <main className="studio-wrap dubbing-studio-wrap"><button className="back-link" onClick={onBack}><ArrowLeft size={16}/> Назад</button><section className="studio-login"><h2>Нужен аккаунт OkParty</h2><p>Сохранять собственные сцены можно после входа.</p></section></main>;
 const videoUrl=scene.video[0]?(scene.video[0].mediaUrl??"/api/v1/media/"+scene.video[0].mediaAssetId+"/file"):null;
 return <main className="studio-wrap dubbing-studio-wrap">
  <button className="back-link" onClick={()=>{reset();onBack();}}><ArrowLeft size={16}/> Назад в Studio</button>
  <header className="studio-heading"><div><div className="eyebrow">DUBBING BUILDER</div><h1>Конструктор <em>дубляжа.</em></h1><p>Одна сцена — один пак. Размечай реплики прямо по видео.</p></div></header>
  <section className="studio-editor studio-editor-single dubbing-editor">
   <div className="editor-title"><div><div className="eyebrow">{editingId?"РЕДАКТИРОВАНИЕ СЦЕНЫ":"НОВАЯ СЦЕНА"}</div><h2>{editingId?"Изменить сцену":"Создать сцену"}</h2></div><span className="dubbing-editor-count">{scene.lines.length} реплик</span></div>
   <div className="dubbing-meta-fields">
    <label className="field"><span>НАЗВАНИЕ СЦЕНЫ / ПАКА</span><input value={title} onChange={e=>setTitle(e.target.value)} maxLength={100} placeholder="Например, Погоня в городе"/></label>
    <label className="field"><span>ОПИСАНИЕ</span><input value={description} onChange={e=>setDescription(e.target.value)} maxLength={1000} placeholder="Что предстоит озвучить?"/></label>
   </div>
   <label className="field dubbing-scene-name"><span>НАЗВАНИЕ ВИДЕОСЦЕНЫ</span><input value={scene.title} onChange={e=>setScene(s=>({...s,title:e.target.value}))} maxLength={120}/></label>
   <MediaAssetPicker value={scene.video} maxFiles={1} disabled={busy} onChange={video=>{setScene(s=>({...s,video}));setCurrentMs(0);setDurationMs(0);}}/>
   <div className="dubbing-workspace">
    <section className="dubbing-video-column">
     <div className="dubbing-preview-sticky">
      {videoUrl?<div className="dubbing-preview-frame">
       <video ref={videoRef} src={videoUrl} controls playsInline preload="metadata" onLoadedMetadata={e=>setDurationMs(Number.isFinite(e.currentTarget.duration)?Math.round(e.currentTarget.duration*1000):0)} onTimeUpdate={e=>setCurrentMs(Math.round(e.currentTarget.currentTime*1000))}/>
       {activeSubtitle&&<div className="dubbing-subtitle-overlay"><span>{scene.roles.find(r=>r.id===activeSubtitle.roleId)?.name??"Персонаж"}</span><strong>{activeSubtitle.text}</strong></div>}
      </div>:<div className="dubbing-video-empty"><Play size={30}/><strong>Загрузи видео сцены</strong><span>Здесь будут отображаться субтитры выбранной реплики.</span></div>}
      <div className="dubbing-video-clock"><Clock3 size={14}/><strong>{(currentMs/1000).toFixed(2)}s</strong><span>/ {(durationMs/1000).toFixed(2)}s</span></div>
      {selectedLine&&<div className="dubbing-selected-line"><span>ВЫБРАННАЯ РЕПЛИКА</span><strong>{scene.roles.find(r=>r.id===selectedLine.roleId)?.name??"Персонаж"}</strong><p>{selectedLine.text||"Текст пока не задан"}</p><button type="button" className="button secondary" onClick={()=>seek(selectedLine.startMs)}><Play size={14}/> К началу реплики</button></div>}
     </div>
    </section>
    <section className="dubbing-lines-column">
     <div className="dubbing-lines-toolbar"><div><div className="eyebrow">СЦЕНАРИЙ</div><h3>Реплики <span>{scene.lines.length}</span></h3></div><button className="button secondary" disabled={scene.lines.length>=500} onClick={()=>{const line={id:id(),roleId:scene.roles[0]?.id??"",text:"",startMs:currentMs,endMs:Math.min(durationMs||currentMs,currentMs+2000)};setScene(s=>({...s,lines:[...s.lines,line]}));setSelectedLineId(line.id);}}><Plus size={14}/> Добавить</button></div>
     <div className="dubbing-line-filters"><label className="dubbing-search"><Search size={15}/><input value={search} onChange={e=>setSearch(e.target.value)} placeholder="Поиск по репликам и ролям"/></label><select value={roleFilter} onChange={e=>setRoleFilter(e.target.value)}><option value="all">Все роли</option>{scene.roles.map(r=><option key={r.id} value={r.id}>{r.name}</option>)}</select></div>
     <div className="dubbing-lines-scroll">
      {filteredLines.map(({line,index})=><article className={"dubbing-line-card "+(selectedLineId===line.id?"active":"")} key={line.id} onClick={()=>setSelectedLineId(line.id)}>
       <div className="dubbing-line-card-head"><strong>#{index+1}</strong><span>{scene.roles.find(r=>r.id===line.roleId)?.name??"Без роли"}</span><button className="studio-icon-action danger" disabled={scene.lines.length===1} onClick={e=>{e.stopPropagation();setScene(s=>({...s,lines:s.lines.filter(x=>x.id!==line.id)}));if(selectedLineId===line.id)setSelectedLineId(null);}}><Trash2 size={14}/></button></div>
       <label className="field"><span>РОЛЬ</span><select value={line.roleId} onClick={e=>e.stopPropagation()} onChange={e=>patchLine(line.id,{roleId:e.target.value})}>{scene.roles.map(r=><option key={r.id} value={r.id}>{r.name}</option>)}</select></label>
       <label className="field"><span>ТЕКСТ РЕПЛИКИ</span><textarea rows={2} maxLength={2000} value={line.text} onClick={e=>e.stopPropagation()} onChange={e=>patchLine(line.id,{text:e.target.value})} placeholder="Введите реплику персонажа…"/></label>
       <div className="dubbing-time-pair">
        <label className="field"><span>НАЧАЛО · МС</span><input type="number" min={0} max={durationMs||undefined} value={line.startMs} onClick={e=>e.stopPropagation()} onChange={e=>patchLine(line.id,{startMs:Math.max(0,Number(e.target.value))})}/></label>
        <label className="field"><span>КОНЕЦ · МС</span><input type="number" min={line.startMs} max={durationMs||undefined} value={line.endMs} onClick={e=>e.stopPropagation()} onChange={e=>patchLine(line.id,{endMs:Math.max(line.startMs,Number(e.target.value))})}/></label>
       </div>
       <div className="dubbing-range-control"><div><span>Начало</span><b>{(line.startMs/1000).toFixed(2)}s</b></div><input aria-label="Слайдер начала реплики" type="range" min={0} max={Math.max(1,durationMs)} step={50} value={Math.min(line.startMs,durationMs||line.startMs)} onClick={e=>e.stopPropagation()} onChange={e=>patchLine(line.id,{startMs:Number(e.target.value),endMs:Math.max(line.endMs,Number(e.target.value))})}/><div><span>Конец</span><b>{(line.endMs/1000).toFixed(2)}s</b></div><input aria-label="Слайдер конца реплики" type="range" min={line.startMs} max={Math.max(line.startMs+1,durationMs)} step={50} value={Math.max(line.startMs,Math.min(line.endMs,durationMs||line.endMs))} onClick={e=>e.stopPropagation()} onChange={e=>patchLine(line.id,{endMs:Number(e.target.value)})}/></div>
       <div className="dubbing-timecode-actions"><button type="button" className="button secondary" disabled={!videoUrl} onClick={e=>{e.stopPropagation();captureTime(line.id,"startMs");}}>Начало из видео</button><button type="button" className="button secondary" disabled={!videoUrl} onClick={e=>{e.stopPropagation();captureTime(line.id,"endMs");}}>Конец из видео</button><button type="button" className="button secondary" disabled={!videoUrl} onClick={e=>{e.stopPropagation();setSelectedLineId(line.id);seek(line.startMs);}}>Перейти</button></div>
      </article>)}
      {!filteredLines.length&&<div className="dubbing-lines-empty">По этому запросу реплики не найдены.</div>}
     </div>
     <div className="dubbing-roles-panel"><div className="dubbing-lines-toolbar"><strong>Роли · {scene.roles.length}</strong><button className="button secondary" disabled={scene.roles.length>=32} onClick={()=>setScene(s=>({...s,roles:[...s.roles,{id:id(),name:"Новый персонаж"}]}))}><Plus size={13}/> Роль</button></div>{scene.roles.map(role=><div className="dubbing-role-edit" key={role.id}><input value={role.name} maxLength={80} onChange={e=>setScene(s=>({...s,roles:s.roles.map(r=>r.id===role.id?{...r,name:e.target.value}:r)}))}/><button className="studio-icon-action danger" disabled={scene.roles.length===1} onClick={()=>setScene(s=>({...s,roles:s.roles.filter(r=>r.id!==role.id),lines:s.lines.filter(l=>l.roleId!==role.id)}))}><X size={14}/></button></div>)}</div>
    </section>
   </div>
   {error&&<div className="inline-error"><X size={15}/>{error}</div>}
   <footer className="editor-footer"><span>1 сцена · {scene.roles.length} ролей · {scene.lines.length} реплик</span><div><button className="button primary" disabled={busy} onClick={()=>void save()}>{busy?"Сохраняем…":editingId?"Сохранить сцену":"Создать сцену"}</button></div></footer>
  </section>
 </main>;
}
