import { useEffect, useMemo, useRef, useState } from "react";
import { Check, Download, Mic, Pause, Play, SkipForward, Square, Trophy, Volume2 } from "lucide-react";
import type { Member } from "./ui-models";

type DubbingLine={id:string;roleId:string;text:string;startMs:number;endMs:number};
type DubbingCommand="dubbing.roles.select"|"dubbing.host.begin"|"dubbing.recording.submit"|"dubbing.host.next"|"dubbing.host.finish"|"dubbing.host.pause"|"dubbing.host.resume";
type DubbingActive={
 phase:string;sceneIndex:number;activeLineIndex:number;activeMemberIndex:number;performanceMode:string;participationMode:string;paused:boolean;
 scene:{id:string;title:string;video:{mediaAssetId:string;mediaUrl?:string};roles:{id:string;name:string}[];lines:DubbingLine[]};
 activeLine?:DubbingLine|null;
 members:{memberId:string;displayName:string;roleIds:string[]}[];
 progress:{memberId:string;displayName:string;completedLines:number;totalLines:number;percentage:number}[];
 myRecordings:{id:string;mediaAssetId:string;lineId:string;durationMs:number}[];
 recordings?:{memberId:string;displayName:string;lineId:string;mediaAssetId:string;mediaUrl?:string;durationMs:number}[]|null;
 results?:{memberId:string;displayName:string;completedLines:number;percentage:number}[]|null;
 scenes?:{index:number;id:string;title:string;video:{mediaAssetId:string;mediaUrl?:string};roles:{id:string;name:string}[];lines:DubbingLine[]}[]|null;
};
const recorderMime=()=>["audio/webm;codecs=opus","audio/webm","audio/ogg;codecs=opus","audio/mp4"].find(x=>MediaRecorder.isTypeSupported(x))??"";

export default function DubbingGameRenderer({active,me,isHost,busy,send,roomCode,onReturnToLobby}:{active:DubbingActive;me:Member;isHost:boolean;busy:boolean;send:(command:DubbingCommand,payload?:Record<string,unknown>)=>void;roomCode:string;onReturnToLobby:()=>void}){
 const [recording,setRecording]=useState(false),[uploading,setUploading]=useState(false),[error,setError]=useState(""),[previewUrl,setPreviewUrl]=useState<string|null>(null);
 const [videoTimeMs,setVideoTimeMs]=useState(0);
 const [composing,setComposing]=useState(false),[renderUrls,setRenderUrls]=useState<Record<number,string>>({}),[composeError,setComposeError]=useState("");
 const recorder=useRef<MediaRecorder|null>(null),streamRef=useRef<MediaStream|null>(null),chunks=useRef<Blob[]>([]),startedAt=useRef(0);
 const line=active.activeLine??active.scene.lines[active.activeLineIndex];
 const myRoles=active.members.find(x=>x.memberId===me.memberId)?.roleIds??[];
 const canPlay=active.members.some(x=>x.memberId===me.memberId);
 const selected=useMemo(()=>new Set(myRoles),[myRoles.join("|")]);
 const video=active.scene.video.mediaUrl??"/api/v1/media/"+active.scene.video.mediaAssetId+"/file";
 const recordings=active.recordings??[];
 const myLineTakes=active.myRecordings.filter(x=>x.lineId===line?.id);
 const completedScenes=active.scenes??[{index:active.sceneIndex,id:active.scene.id,title:active.scene.title,video:active.scene.video,roles:active.scene.roles,lines:active.scene.lines}];
 const composeAll=async()=>{
  setComposing(true);setComposeError("");
  try{
   const next:Record<number,string>={};
   for(const scene of completedScenes){
    const response=await fetch("/api/v1/rooms/"+encodeURIComponent(roomCode)+"/dubbing/renders/"+scene.index,{method:"POST",credentials:"include"});
    if(!response.ok){const body=await response.json().catch(()=>({}));throw new Error(body.error??"Не удалось собрать сцену "+(scene.index+1));}
    await response.json();
    next[scene.index]="/api/v1/rooms/"+encodeURIComponent(roomCode)+"/dubbing/renders/"+scene.index;
    setRenderUrls(current=>({...current,...next}));
   }
  }catch(e){setComposeError(e instanceof Error?e.message:"Ошибка сведения аудио");}
  finally{setComposing(false);}
 };
 useEffect(()=>()=>{streamRef.current?.getTracks().forEach(t=>t.stop());if(previewUrl)URL.revokeObjectURL(previewUrl);},[previewUrl]);
 const startRecording=async()=>{
  setError("");
  if(!navigator.mediaDevices?.getUserMedia||!window.MediaRecorder){setError("Браузер не поддерживает запись аудио.");return;}
  try{
   const stream=await navigator.mediaDevices.getUserMedia({audio:{echoCancellation:true,noiseSuppression:true,autoGainControl:true}});
   streamRef.current=stream;chunks.current=[];
   const mimeType=recorderMime();
   const mediaRecorder=new MediaRecorder(stream,mimeType?{mimeType}:undefined);
   recorder.current=mediaRecorder;startedAt.current=performance.now();
   mediaRecorder.ondataavailable=e=>{if(e.data.size)chunks.current.push(e.data);};
   mediaRecorder.onstop=async()=>{
    stream.getTracks().forEach(t=>t.stop());streamRef.current=null;
    const blob=new Blob(chunks.current,{type:mediaRecorder.mimeType||"audio/webm"});
    if(!blob.size){setError("Не удалось получить аудиозапись.");return;}
    const local=URL.createObjectURL(blob);setPreviewUrl(old=>{if(old)URL.revokeObjectURL(old);return local;});
    const durationMs=Math.max(100,Math.round(performance.now()-startedAt.current));
    setUploading(true);
    try{
     const form=new FormData();form.append("file",blob,"dubbing-take."+((blob.type.includes("mp4"))?"m4a":blob.type.includes("ogg")?"ogg":"webm"));form.append("durationMs",String(durationMs));form.append("lineId",line.id);
     const response=await fetch("/api/v1/rooms/"+encodeURIComponent(roomCode)+"/dubbing/recordings",{method:"POST",credentials:"include",body:form});
     if(!response.ok){const body=await response.json().catch(()=>({}));throw new Error(body.error??"Не удалось загрузить запись.");}
     const take=await response.json() as {id:string;durationMs:number};
     send("dubbing.recording.submit",{mediaAssetId:take.id,lineId:line.id,durationMs:take.durationMs});
    }catch(e){setError(e instanceof Error?e.message:"Ошибка загрузки аудио");}
    finally{setUploading(false);}
   };
   mediaRecorder.start(250);setRecording(true);
  }catch(e){setError(e instanceof Error?e.message:"Нет доступа к микрофону.");}
 };
 const stopRecording=()=>{if(recorder.current&&recorder.current.state!=="inactive"){recorder.current.stop();setRecording(false);}};
 return <main className={"dubbing-session "+(me.isBigScreen?"is-big-screen":"is-controller")}>
  <header className="dubbing-header"><div><div className="eyebrow">OKPARTY · ДУБЛЯЖ</div><h1>{active.phase==="completed"?"Премьера состоялась":active.scene.title}</h1></div><span className="dubbing-phase">{active.phase==="role-selection"?"Выбор ролей":active.phase==="recording"?"Запись дубляжа":"Результаты"}</span></header>
  {active.phase!=="completed"&&<section className="dubbing-stage"><div className="dubbing-video dubbing-game-video"><video src={video} controls playsInline preload="metadata" onTimeUpdate={event=>setVideoTimeMs(Math.round(event.currentTarget.currentTime*1000))}/><div className="dubbing-subtitle-overlay" aria-live="polite">{active.scene.lines.find(item=>videoTimeMs>=item.startMs&&(item.endMs<=item.startMs||videoTimeMs<=item.endMs)) ? <><span>{active.scene.roles.find(role=>role.id===active.scene.lines.find(item=>videoTimeMs>=item.startMs&&(item.endMs<=item.startMs||videoTimeMs<=item.endMs))?.roleId)?.name??"Персонаж"}</span><strong>{active.scene.lines.find(item=>videoTimeMs>=item.startMs&&(item.endMs<=item.startMs||videoTimeMs<=item.endMs))?.text}</strong></> : <span className="dubbing-subtitle-placeholder">Субтитры появятся во время реплик</span>}</div></div>
   {active.phase==="role-selection"?<section className="dubbing-role-panel">{active.participationMode==="by-role"?<><h2>Выбери персонажей</h2><p>Можно взять несколько ролей. Роли других игроков уже могут быть заняты.</p><div className="dubbing-role-list">{active.scene.roles.map(role=><label key={role.id}><input type="checkbox" checked={selected.has(role.id)} disabled={busy||!canPlay} onChange={e=>{const next=new Set(selected);e.target.checked?next.add(role.id):next.delete(role.id);send("dubbing.roles.select",{roleIds:[...next]});}}/><span>{role.name}</span></label>)}</div></>:<><h2>Распределение по репликам</h2><p>Ведущий будет вызывать участников по очереди. Роли отдельно выбирать не нужно.</p></>}{isHost&&<button className="button primary" disabled={busy||(active.participationMode==="by-role"&&active.members.some(x=>!x.roleIds.length))} onClick={()=>send("dubbing.host.begin")}>Начать озвучку <Play size={15}/></button>}</section>
   :<section className="dubbing-line-panel"><div className="eyebrow">РЕПЛИКА {active.activeLineIndex+1} / {active.scene.lines.length}</div><h2>{line?.text??"Сцена завершена"}</h2><p>{active.scene.roles.find(x=>x.id===line?.roleId)?.name??"Персонаж"} · {line?.startMs??0}–{line?.endMs??0} мс</p>
    {canPlay&&line&&<div className="dubbing-recorder"><div className="dubbing-recorder-heading"><Mic size={17}/><strong>Твоя озвучка</strong><span>{myLineTakes.length?"Записей: "+myLineTakes.length:"Пока нет записи"}</span></div>{previewUrl&&<audio controls src={previewUrl}/>}<div className="dubbing-host-controls"><button className="button primary" disabled={busy||uploading||recording} onClick={()=>void startRecording()}><Mic size={15}/> {myLineTakes.length?"Записать ещё раз":"Начать запись"}</button><button className="button secondary" disabled={!recording} onClick={stopRecording}><Square size={14}/> Стоп</button>{uploading&&<span>Загружаем запись…</span>}</div></div>}
    {isHost&&<div className="dubbing-host-controls"><button className="button secondary" disabled={busy} onClick={()=>send(active.paused?"dubbing.host.resume":"dubbing.host.pause")}>{active.paused?<Play size={15}/>:<Pause size={15}/>} {active.paused?"Продолжить":"Пауза"}</button><button className="button primary" disabled={busy} onClick={()=>send("dubbing.host.next")}>Следующая реплика <SkipForward size={15}/></button></div>}
    {error&&<div className="inline-error">{error}</div>}
   </section>}
  </section>}
  <section className="dubbing-progress"><div className="room-catalog-section-title"><h2>{active.phase==="completed"?"Итоги озвучки":"Прогресс команды"}</h2><span>{active.progress.length} участников</span></div>{active.progress.map(p=><div className="dubbing-progress-row" key={p.memberId}><div><strong>{p.displayName}</strong><span>{p.completedLines} реплик</span></div><div className="dubbing-progress-track"><i style={{width:p.percentage+"%"}}/></div><b>{p.percentage}%</b></div>)}</section>
  {active.phase==="completed"&&<section className="dubbing-results"><h2><Trophy size={20}/> Готовые дорожки</h2>{recordings.map(r=><div className="dubbing-take" key={r.memberId+"-"+r.lineId}><span>{r.displayName} · {r.lineId}</span><audio controls src={"/api/v1/rooms/"+encodeURIComponent(roomCode)+"/dubbing/recordings/"+r.mediaAssetId}/></div>)}<p><Volume2 size={15}/> Сведение синхронизирует последние записи каждого участника с таймкодами реплик.</p><button className="button primary" disabled={composing} onClick={()=>void composeAll()}>{composing?"Сводим аудио…":"Собрать финальное видео"} <Play size={15}/></button>{composeError&&<div className="inline-error">{composeError}</div>}{completedScenes.map(scene=>renderUrls[scene.index]&&<div className="dubbing-final-render" key={scene.index}><h3>{scene.title}</h3><video controls playsInline src={renderUrls[scene.index]}/><a className="button secondary" href={renderUrls[scene.index]} download={"okparty-dubbing-scene-"+(scene.index+1)+".mp4"}><Download size={15}/> Скачать видео</a></div>)}<button className="button secondary" onClick={onReturnToLobby}><Check size={15}/> Вернуться в комнату</button></section>}
 </main>;
}
