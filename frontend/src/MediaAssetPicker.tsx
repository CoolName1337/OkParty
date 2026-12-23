import { useEffect, useMemo, useState } from "react";
import { createPortal } from "react-dom";
import { AudioLines, Check, FileImage, Film, Filter, Image as ImageIcon, LoaderCircle, Plus, Search, Trash2, X } from "lucide-react";
import type { MediaAssetReference } from "./ui-models";
import { useMediaLibrary } from "./MediaLibraryContext";

type Props = { value: MediaAssetReference[]; onChange: (next: MediaAssetReference[]) => void; disabled?: boolean; maxFiles?: number; locale?: "ru" | "en" };
type Asset = MediaAssetReference & { mediaUrl?:string };
type Kind = "all"|"image"|"video"|"audio";
const kindOf=(type:string):Kind=>type.startsWith("image/")?"image":type.startsWith("video/")?"video":type.startsWith("audio/")?"audio":"all";

export default function MediaAssetPicker({value,onChange,disabled=false,maxFiles=10,locale="ru"}:Props){
 const en=locale==="en";
 const [busy,setBusy]=useState(false); const [error,setError]=useState("");
 const {assets:library,ensureLoaded,upsert,remove}=useMediaLibrary(); const [open,setOpen]=useState(false);
 const [filter,setFilter]=useState<Kind>("all"); const [query,setQuery]=useState("");
 const [loading,setLoading]=useState(false);
 useEffect(()=>{if(!open)return;let cancelled=false;setLoading(true);ensureLoaded().catch(()=>{if(!cancelled)setError(en?"Could not load media library.":"Не удалось загрузить медиатеку.");}).finally(()=>{if(!cancelled)setLoading(false);});return()=>{cancelled=true;};},[open,en,ensureLoaded]);
 useEffect(()=>{if(!open)return;const onKey=(event:KeyboardEvent)=>{if(event.key==="Escape")setOpen(false);};window.addEventListener("keydown",onKey);return()=>window.removeEventListener("keydown",onKey);},[open]);
 const upload=async(file:File)=>{
  if(file.size>100*1024*1024){setError(en?"File exceeds 100 MB.":"Файл больше 100 МБ.");return;}
  if(value.length>=maxFiles){setError(en?`Attach up to ${maxFiles} files.`:`Можно прикрепить не более ${maxFiles} файлов.`);return;}
  setBusy(true);setError("");
  try{const form=new FormData();form.append("file",file);const response=await fetch("/api/v1/media",{method:"POST",credentials:"include",body:form});
   if(!response.ok){let message=en?"Could not upload media":"Не удалось загрузить медиа";try{const body=await response.json();message=body.error??message;}catch{}throw new Error(message);}
   const asset=await response.json() as {id:string;fileName:string;contentType:string;mediaUrl?:string};
   const ref:Asset={mediaAssetId:asset.id,fileName:asset.fileName,contentType:asset.contentType,mediaUrl:asset.mediaUrl,altText:""};
   upsert(ref);onChange([...value,ref]);
  }catch(e){setError(e instanceof Error?e.message:(en?"Media upload failed.":"Ошибка загрузки медиа"));}finally{setBusy(false);}
 };
 const available=useMemo(()=>library.filter(asset=>!value.some(x=>x.mediaAssetId===asset.mediaAssetId)&&
  (filter==="all"||kindOf(asset.contentType)===filter)&&asset.fileName.toLowerCase().includes(query.toLowerCase())),[library,value,filter,query]);
 const add=(asset:Asset)=>{if(value.length<maxFiles)onChange([...value,asset]);};
 const deleteAsset=async(asset:Asset)=>{
  setError("");
  try{
   const response=await fetch("/api/v1/media/"+asset.mediaAssetId,{method:"DELETE",credentials:"include"});
   if(!response.ok){let message=en?"Could not delete this file":"Не удалось удалить файл";try{const body=await response.json();message=body.error??message;}catch{}throw new Error(message);}
   remove(asset.mediaAssetId);
   onChange(value.filter(item=>item.mediaAssetId!==asset.mediaAssetId));
  }catch(error){setError(error instanceof Error?error.message:(en?"Could not delete this file":"Не удалось удалить файл"));}
 };
 const label=(kind:Kind)=>kind==="all"?(en?"All":"Все"):kind==="image"?(en?"Images & GIFs":"Изображения и GIF"):kind==="video"?(en?"Video":"Видео"):(en?"Audio":"Аудио");
 return <div className="media-asset-picker">
  <div className="media-asset-picker-actions">
   <label className="button secondary media-asset-upload"><Plus size={15}/>{busy?<><LoaderCircle size={15} className="spin"/>{en?"Uploading…":"Загружаем…"}</>:en?"Upload media":"Загрузить медиа"}
    <input type="file" accept="image/jpeg,image/png,image/gif,image/webp,image/avif,image/bmp,video/mp4,video/webm,video/quicktime,audio/mpeg,audio/wav,audio/ogg,audio/mp4,audio/flac" disabled={disabled||busy||value.length>=maxFiles} onChange={e=>{const f=e.target.files?.[0];if(f)void upload(f);e.currentTarget.value="";}} hidden/>
   </label>
   <button type="button" className="button secondary media-library-toggle" disabled={disabled||busy} onClick={()=>setOpen(true)}><Filter size={14}/>{en?"Open media library":"Открыть медиатеку"} <span>{library.length}</span></button>
  </div>
  <div className="media-asset-selected">{value.map(asset=>{const src=asset.mediaUrl??`/api/v1/media/${asset.mediaAssetId}/file`;return <article className="media-asset-card" key={asset.mediaAssetId}>
   {asset.contentType.startsWith("image/")?<img src={src} alt={asset.altText||asset.fileName}/>:asset.contentType.startsWith("video/")?<video src={src} controls playsInline preload="metadata"/>:asset.contentType.startsWith("audio/")?<audio src={src} controls preload="metadata"/>:<FileImage size={22}/>}
   <div><strong>{asset.fileName}</strong><small>{label(kindOf(asset.contentType))}</small></div><div className="media-asset-card-actions"><button type="button" disabled={disabled||busy} onClick={()=>onChange(value.filter(x=>x.mediaAssetId!==asset.mediaAssetId))} aria-label={en?"Detach file":"Убрать вложение"} title={en?"Detach":"Убрать вложение"}><X size={15}/></button><button type="button" disabled={disabled||busy} onClick={()=>void deleteAsset(asset)} aria-label={en?"Delete file from library":"Удалить файл из медиатеки"} title={en?"Delete from library":"Удалить из медиатеки"}><Trash2 size={15}/></button></div>
  </article>;})}{value.length===0&&<small className="media-asset-empty">{en?"No media attached yet":"Медиа пока не добавлено"}</small>}</div>
  {error&&<small className="inline-error">{error}</small>}
  {open&&createPortal(<div className="media-library-backdrop" role="presentation" onMouseDown={e=>{if(e.target===e.currentTarget)setOpen(false);}}>
   <section className="media-library-modal" role="dialog" aria-modal="true" aria-labelledby="media-library-title">
    <header><div><span className="eyebrow">{en?"YOUR FILES":"ТВОИ ФАЙЛЫ"}</span><h2 id="media-library-title">{en?"Media library":"Медиатека"}</h2><p>{en?"Choose files to attach to this question.":"Выбери файлы для этого вопроса."}</p></div><button type="button" className="icon-button" onClick={()=>setOpen(false)} aria-label={en?"Close":"Закрыть"}><X size={20}/></button></header>
    <div className="media-library-toolbar"><label className="media-library-search"><Search size={16}/><input value={query} onChange={e=>setQuery(e.target.value)} placeholder={en?"Search files…":"Поиск файлов…"}/></label><div className="media-library-filters">{(["all","image","video","audio"] as Kind[]).map(k=><button type="button" key={k} className={filter===k?"active":""} onClick={()=>setFilter(k)}>{k==="all"?<Filter size={13}/>:k==="image"?<ImageIcon size={13}/>:k==="video"?<Film size={13}/>:<AudioLines size={13}/>} {label(k)}</button>)}</div></div>
    <div className="media-library-grid">{loading?<div className="media-library-empty"><LoaderCircle className="spin"/>{en?"Loading files…":"Загружаем файлы…"}</div>:available.length===0?<div className="media-library-empty">{en?"No matching files. Upload one to get started.":"Ничего не найдено. Загрузи первый файл."}</div>:available.map(asset=>{const src=asset.mediaUrl??`/api/v1/media/${asset.mediaAssetId}/file`;return <button type="button" className="media-library-tile" key={asset.mediaAssetId} disabled={value.length>=maxFiles} onClick={()=>add(asset)}>
     <span className="media-library-thumb">{asset.contentType.startsWith("image/")?<img src={src} alt=""/>:asset.contentType.startsWith("video/")?<><Film size={28}/><small>VIDEO</small></>:<AudioLines size={28}/>}</span><strong title={asset.fileName}>{asset.fileName}</strong><small>{label(kindOf(asset.contentType))}</small><span className="media-library-add"><Plus size={14}/>{en?"Add":"Добавить"}</span>
    </button>;})}</div>
    <footer><span>{value.length}/{maxFiles} {en?"attached":"прикреплено"}</span><button type="button" className="button primary" onClick={()=>setOpen(false)}><Check size={15}/>{en?"Done":"Готово"}</button></footer>
   </section>
  </div>,document.body)}
 </div>;
}
