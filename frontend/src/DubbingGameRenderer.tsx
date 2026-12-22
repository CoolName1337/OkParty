import { useMemo } from "react";
import { Check, Pause, Play, SkipForward, Trophy } from "lucide-react";
import type { Member } from "./ui-models";

type DubbingLine={id:string;roleId:string;text:string;startMs:number;endMs:number};
type DubbingActive={
 phase:string;sceneIndex:number;activeLineIndex:number;activeMemberIndex:number;performanceMode:string;participationMode:string;paused:boolean;
 scene:{id:string;title:string;video:{mediaAssetId:string;mediaUrl?:string};roles:{id:string;name:string}[];lines:DubbingLine[]};activeLine?:DubbingLine|null;
 members:{memberId:string;displayName:string;roleIds:string[]}[];
 progress:{memberId:string;displayName:string;completedLines:number;totalLines:number;percentage:number}[];
 myRecordings:{id:string;mediaAssetId:string;lineId:string;durationMs:number}[];
 recordings?:{memberId:string;displayName:string;lineId:string;mediaAssetId:string;mediaUrl?:string;durationMs:number}[]|null;
 results?:{memberId:string;displayName:string;completedLines:number;percentage:number}[]|null;
};
export default function DubbingGameRenderer({active,me,isHost,busy,send,onReturnToLobby}:{active:DubbingActive;me:Member;isHost:boolean;busy:boolean;send:(command:string,payload?:unknown)=>void;onReturnToLobby:()=>void}){
 const line=active.activeLine??active.scene.lines[active.activeLineIndex];
 const myRoles=active.members.find(x=>x.memberId===me.memberId)?.roleIds??[];\n const canPlay=active.members.some(x=>x.memberId===me.memberId);
 const selected=useMemo(()=>new Set(myRoles),[myRoles.join("|")]);
 const video=active.scene.video.mediaUrl??"/api/v1/media/"+active.scene.video.mediaAssetId+"/file";
 const recordings=active.recordings??[];
 return <main className={"dubbing-session "+(me.isBigScreen?"is-big-screen":"is-controller")}>
  <header className="dubbing-header"><div><div className="eyebrow">OKPARTY · ДУБЛЯЖ</div><h1>{active.phase==="completed"?"Премьера состоялась":active.scene.title}</h1></div><span className="dubbing-phase">{active.phase==="role-selection"?"Выбор ролей":active.phase==="recording"?"Запись дубляжа":"Результаты"}</span></header>
  {active.phase!=="completed"&&<section className="dubbing-stage"><div className="dubbing-video"><video src={video} controls playsInline preload="metadata"/></div>
   {active.phase==="role-selection"?<section className="dubbing-role-panel">{active.participationMode==="by-role"?<><h2>Выбери персонажей</h2><p>Можно взять несколько ролей. Роли других игроков уже могут быть заняты.</p><div className="dubbing-role-list">{active.scene.roles.map(role=><label key={role.id}><input type="checkbox" checked={selected.has(role.id)} disabled={busy||!canPlay} onChange={e=>{const next=new Set(selected);e.target.checked?next.add(role.id):next.delete(role.id);send("dubbing.roles.select",{roleIds:[...next]});}}/><span>{role.name}</span></label>)}</div></>:<><h2>Распределение по репликам</h2><p>Ведущий будет вызывать участников по очереди. Роли отдельно выбирать не нужно.</p></>}{isHost&&<button className="button primary" disabled={busy||(active.participationMode==="by-role"&&active.members.some(x=>!x.roleIds.length))} onClick={()=>send("dubbing.host.begin")}>Начать озвучку <Play size={15}/></button>}</section>
   :<section className="dubbing-line-panel"><div className="eyebrow">РЕПЛИКА {active.activeLineIndex+1} / {active.scene.lines.length}</div><h2>{line?.text??"Сцена завершена"}</h2><p>{active.scene.roles.find(x=>x.id===line?.roleId)?.name??"Персонаж"} · {line?.startMs??0}–{line?.endMs??0} мс</p>{!isHost&&<div className="dubbing-recording-note">Подготовь голос и запиши реплику на своём устройстве. Подключение захвата и загрузки аудио будет доступно после включения session-recording pipeline.</div>}{isHost&&<div className="dubbing-host-controls"><button className="button secondary" disabled={busy} onClick={()=>send(active.paused?"dubbing.host.resume":"dubbing.host.pause")}>{active.paused?<Play size={15}/>:<Pause size={15}/>} {active.paused?"Продолжить":"Пауза"}</button><button className="button primary" disabled={busy} onClick={()=>send("dubbing.host.next")}>Следующая реплика <SkipForward size={15}/></button></div>}</section>}
  </section>}
  <section className="dubbing-progress"><div className="room-catalog-section-title"><h2>{active.phase==="completed"?"Итоги озвучки":"Прогресс команды"}</h2><span>{active.progress.length} участников</span></div>{active.progress.map(p=><div className="dubbing-progress-row" key={p.memberId}><div><strong>{p.displayName}</strong><span>{p.completedLines} реплик</span></div><div className="dubbing-progress-track"><i style={{width:p.percentage+"%"}}/></div><b>{p.percentage}%</b></div>)}</section>
  {active.phase==="completed"&&<section className="dubbing-results"><h2><Trophy size={20}/> Готовые дорожки</h2>{recordings.map(r=><div className="dubbing-take" key={r.memberId+"-"+r.lineId}><span>{r.displayName} · {r.lineId}</span>{r.mediaUrl?<audio controls src={r.mediaUrl}/>:<span>Аудио загружено</span>}</div>)}<button className="button primary" onClick={onReturnToLobby}>Вернуться в комнату <Check size={15}/></button></section>}
 </main>;
}
