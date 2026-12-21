import { useEffect, useState } from "react";
import { FileImage, LoaderCircle, Plus, X } from "lucide-react";
import type { MediaAssetReference } from "./ui-models";

type Props = { value: MediaAssetReference[]; onChange: (next: MediaAssetReference[]) => void; disabled?: boolean; maxFiles?: number; locale?: "ru" | "en" };

export default function MediaAssetPicker({value,onChange,disabled=false,maxFiles=10,locale="ru"}:Props){
  const en=locale==="en";
  const [busy,setBusy]=useState(false);
  const [error,setError]=useState("");
  const [library,setLibrary]=useState<MediaAssetReference[]>([]);
  const [libraryOpen,setLibraryOpen]=useState(false);
  useEffect(()=>{fetch("/api/v1/media",{credentials:"include"}).then(response=>response.ok?response.json():[]).then((assets:Array<{id:string;fileName:string;contentType:string}>)=>setLibrary(assets.map(asset=>({mediaAssetId:asset.id,fileName:asset.fileName,contentType:asset.contentType})))).catch(()=>setError(en?"Could not load media library.":"Не удалось загрузить медиатеку."));},[en]);
  const upload=async(file:File)=>{
    if(file.size>100*1024*1024){setError(en?"File exceeds 100 MB.":"Файл больше 100 МБ.");return;}
    if(value.length>=maxFiles){setError(en?`You can attach up to ${maxFiles} files.`:`Можно прикрепить не более ${maxFiles} файлов.`);return;}
    setBusy(true);setError("");
    try{
      const form=new FormData();form.append("file",file);
      const response=await fetch("/api/v1/media",{method:"POST",credentials:"include",body:form});
      if(!response.ok){let message=en?"Could not upload media":"Не удалось загрузить медиа";try{const body=await response.json();message=body.error??message;}catch{}throw new Error(message);}
      const asset=await response.json() as {id:string;fileName:string;contentType:string};
      const reference={mediaAssetId:asset.id,fileName:asset.fileName,contentType:asset.contentType,altText:""};
      setLibrary(current=>[reference,...current.filter(x=>x.mediaAssetId!==asset.id)]);
      onChange([...value,reference]);
    }catch(e){setError(e instanceof Error?e.message:(en?"Media upload failed.":"Ошибка загрузки медиа"));}finally{setBusy(false);}
  };
  return <div className="media-asset-picker">
    <div className="eyebrow">{en?"MEDIA FILES":"МЕДИАФАЙЛЫ"}</div>
    <label className="button secondary media-asset-upload"><Plus size={15}/>{busy?<><LoaderCircle size={15} className="spin"/> {en?"Uploading…":"Загружаем…"}</>:en?"Add image, GIF, video or audio":"Добавить фото, GIF, видео или аудио"}
      <input type="file" accept="image/jpeg,image/png,image/gif,image/webp,image/avif,image/bmp,video/mp4,video/webm,video/quicktime,audio/mpeg,audio/wav,audio/ogg,audio/mp4,audio/flac" disabled={disabled||busy||value.length>=maxFiles} onChange={e=>{const file=e.target.files?.[0];if(file)void upload(file);e.currentTarget.value="";}} hidden/>
    </label>
    <button type="button" className="button secondary media-library-toggle" disabled={disabled||busy||library.length===0} onClick={()=>setLibraryOpen(open=>!open)}>{en?"Choose from media library":"Выбрать из медиатеки"} · {library.length}</button>
    {libraryOpen&&<div className="media-library-list">{library.filter(asset=>!value.some(selected=>selected.mediaAssetId===asset.mediaAssetId)).map(asset=><div className="media-library-row" key={asset.mediaAssetId}><span>{asset.contentType.startsWith("image/")?(en?"Image":"Изображение"):asset.contentType.startsWith("video/")?(en?"Video":"Видео"):(en?"Audio":"Аудио")}</span><strong>{asset.fileName}</strong><button type="button" disabled={value.length>=maxFiles} onClick={()=>onChange([...value,asset])}>{en?"Add":"Добавить"}</button></div>)}</div>}
    {value.map(asset=>{
      const src=asset.mediaUrl??`/api/v1/media/${asset.mediaAssetId}/file`;
      return <article className="media-asset-card" key={asset.mediaAssetId}>
        {asset.contentType.startsWith("image/")?<img src={src} alt={asset.altText||asset.fileName}/>:asset.contentType.startsWith("video/")?<video src={src} controls playsInline preload="metadata"/>:asset.contentType.startsWith("audio/")?<audio src={src} controls preload="metadata"/>:<FileImage size={25}/>}
        <div><strong>{asset.fileName}</strong><small>{asset.contentType.startsWith("image/")?(en?"Image / GIF":"Изображение / GIF"):asset.contentType.startsWith("video/")?(en?"Video":"Видео"):(en?"Audio":"Аудио")}</small></div>
        <button type="button" disabled={disabled||busy} onClick={()=>onChange(value.filter(x=>x.mediaAssetId!==asset.mediaAssetId))} aria-label={en?"Remove file":"Убрать файл"}><X size={15}/></button>
      </article>;
    })}
    {error&&<small className="inline-error">{error}</small>}
  </div>;
}
