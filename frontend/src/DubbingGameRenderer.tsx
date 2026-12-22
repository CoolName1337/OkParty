import { useEffect, useMemo, useRef, useState } from "react";
import { Check, Download, Mic, Pause, Play, SkipForward, Square, Trophy, Volume2, Users, Headphones } from "lucide-react";
import type { Member } from "./ui-models";

type DubbingLine = { id: string; roleId: string; text: string; startMs: number; endMs: number };
type DubbingAudioStem = { mediaAssetId: string; mediaUrl?: string };
type DubbingCommand =
  | "dubbing.roles.select" | "dubbing.host.begin" | "dubbing.recording.submit"
  | "dubbing.host.next" | "dubbing.host.finish" | "dubbing.host.pause" | "dubbing.host.resume";
type DubbingActive = {
  phase: string;
  sceneIndex: number;
  activeLineIndex: number;
  activeMemberIndex: number;
  performanceMode: "sequential" | "parallel";
  participationMode: "by-line" | "by-role";
  allowDuplicateRoles: boolean;
  maxRetakes: number;
  paused: boolean;
  scene: {
    id: string;
    title: string;
    video: { mediaAssetId: string; mediaUrl?: string };
    audio?: { background?: DubbingAudioStem | null; dialogue?: DubbingAudioStem | null; backgroundVolume?: number };
    roles: { id: string; name: string }[];
    lines: DubbingLine[];
  };
  activeLine?: DubbingLine | null;
  members: { memberId: string; displayName: string; roleIds: string[] }[];
  progress: { memberId: string; displayName: string; completedLines: number; totalLines: number; percentage: number }[];
  myRecordings: { id: string; mediaAssetId: string; lineId: string; durationMs: number }[];
  recordings?: { memberId: string; displayName: string; lineId: string; mediaAssetId: string; mediaUrl?: string; durationMs: number }[] | null;
  results?: { memberId: string; displayName: string; completedLines: number; percentage: number }[] | null;
  scenes?: { index: number; id: string; title: string; video: { mediaAssetId: string; mediaUrl?: string }; audio?: { background?: DubbingAudioStem | null; dialogue?: DubbingAudioStem | null; backgroundVolume?: number }; roles: { id: string; name: string }[]; lines: DubbingLine[] }[] | null;
};
const recorderMime = () => ["audio/webm;codecs=opus", "audio/webm", "audio/ogg;codecs=opus", "audio/mp4"].find(x => MediaRecorder.isTypeSupported(x)) ?? "";

export default function DubbingGameRenderer({
  active, me, isHost, busy, send, roomCode, onReturnToLobby
}: {
  active: DubbingActive;
  me: Member;
  isHost: boolean;
  busy: boolean;
  send: (command: DubbingCommand, payload?: Record<string, unknown>) => void;
  roomCode: string;
  onReturnToLobby: () => void;
}) {
  const [recording, setRecording] = useState(false);
  const [uploading, setUploading] = useState(false);
  const [error, setError] = useState("");
  const [previewUrl, setPreviewUrl] = useState<string | null>(null);
  const [videoTimeMs, setVideoTimeMs] = useState(0);
  const [draftRoleIds, setDraftRoleIds] = useState<string[]>([]);
  const [selectedLineId, setSelectedLineId] = useState("");
  const [playBackgroundStem, setPlayBackgroundStem] = useState(true);
  const [playDialogueStem, setPlayDialogueStem] = useState(true);
  const [composing, setComposing] = useState(false);
  const [renderUrls, setRenderUrls] = useState<Record<number, string>>({});
  const [composeError, setComposeError] = useState("");
  const recorder = useRef<MediaRecorder | null>(null);
  const streamRef = useRef<MediaStream | null>(null);
  const chunks = useRef<Blob[]>([]);
  const startedAt = useRef(0);
  const videoRef = useRef<HTMLVideoElement | null>(null);
  const backgroundAudioRef = useRef<HTMLAudioElement | null>(null);
  const dialogueAudioRef = useRef<HTMLAudioElement | null>(null);

  const myRoles = active.members.find(x => x.memberId === me.memberId)?.roleIds ?? [];
  const myRoleKey = myRoles.join("|");
  useEffect(() => setDraftRoleIds(myRoles), [me.memberId, myRoleKey, active.phase]);
  const selected = useMemo(() => new Set(draftRoleIds), [draftRoleIds]);
  const canPlay = active.members.some(x => x.memberId === me.memberId);
  useEffect(() => {
    setSelectedLineId(active.activeLine?.id ?? active.scene.lines[0]?.id ?? "");
  }, [active.scene.id, active.phase, active.activeLine?.id, active.participationMode]);
  const line = active.performanceMode === "parallel"
    ? active.scene.lines.find(item => item.id === selectedLineId)
    : active.activeLine ?? (active.participationMode === "by-line" ? active.scene.lines[active.activeLineIndex] : undefined);
  const activeActor = active.members[active.activeMemberIndex];
  const roleForLine = line ? active.scene.roles.find(role => role.id === line.roleId) : undefined;
  const myLineTakes = line ? active.myRecordings.filter(x => x.lineId === line.id) : [];
  const canRecord = Boolean(canPlay && line &&
    (active.participationMode !== "by-role" || myRoles.includes(line.roleId)) &&
    (active.performanceMode !== "sequential" || activeActor?.memberId === me.memberId));
  const video = active.scene.video.mediaUrl ?? "/api/v1/media/" + active.scene.video.mediaAssetId + "/file";
  const backgroundAudioUrl = active.scene.audio?.background?.mediaUrl;
  const dialogueAudioUrl = active.scene.audio?.dialogue?.mediaUrl;
  const hasSeparatedAudio = Boolean(backgroundAudioUrl || dialogueAudioUrl);
  const backgroundVolume = Math.max(0, Math.min(1, active.scene.audio?.backgroundVolume ?? 0.85));
  const recordings = active.recordings ?? [];
  const completedScenes = active.scenes ?? [{
    index: active.sceneIndex, id: active.scene.id, title: active.scene.title,
    video: active.scene.video, audio: active.scene.audio, roles: active.scene.roles, lines: active.scene.lines
  }];
  const assignedRoleIds = new Set(active.members.flatMap(member => member.roleIds));
  const requiredRoleIds = [...new Set(active.scene.lines.map(item => item.roleId))];
  const missingRoles = requiredRoleIds.filter(roleId => !assignedRoleIds.has(roleId));
  const lineCount = active.progress[0]?.totalLines ?? active.scene.lines.length;
  const lineNumber = line
    ? (active.performanceMode === "sequential" ? active.activeLineIndex + 1 : active.scene.lines.findIndex(item => item.id === line.id) + 1)
    : active.activeLineIndex + 1;
  const displayedLineCount = active.performanceMode === "parallel" ? active.scene.lines.length : lineCount;

  const syncStemPlayback = () => {
    const player = videoRef.current;
    if (!player) return;
    const sync = (audio: HTMLAudioElement | null, enabled: boolean, volume: number) => {
      if (!audio) return;
      audio.volume = volume;
      if (Math.abs(audio.currentTime - player.currentTime) > 0.25) audio.currentTime = player.currentTime;
      if (player.paused || !enabled) audio.pause();
      else void audio.play().catch(() => undefined);
    };
    sync(backgroundAudioRef.current, playBackgroundStem, backgroundVolume);
    sync(dialogueAudioRef.current, playDialogueStem, 1);
  };
  const pauseStemPlayback = () => {
    backgroundAudioRef.current?.pause();
    dialogueAudioRef.current?.pause();
  };
  useEffect(() => {
    if (videoRef.current && !videoRef.current.paused) syncStemPlayback();
    else pauseStemPlayback();
  }, [playBackgroundStem, playDialogueStem, backgroundAudioUrl, dialogueAudioUrl, active.scene.id]);
  const stopRecording = () => {
    if (recorder.current && recorder.current.state !== "inactive") {
      recorder.current.stop();
      setRecording(false);
    }
  };

  const startRecording = async () => {
    if (!line || !canRecord) return;
    setError("");
    if (!navigator.mediaDevices?.getUserMedia || !window.MediaRecorder) {
      setError("Браузер не поддерживает запись аудио.");
      return;
    }
    try {
      const stream = await navigator.mediaDevices.getUserMedia({
        audio: { echoCancellation: true, noiseSuppression: true, autoGainControl: true }
      });
      streamRef.current = stream;
      chunks.current = [];
      const mimeType = recorderMime();
      const mediaRecorder = new MediaRecorder(stream, mimeType ? { mimeType } : undefined);
      recorder.current = mediaRecorder;
      startedAt.current = performance.now();
      mediaRecorder.ondataavailable = event => { if (event.data.size) chunks.current.push(event.data); };
      mediaRecorder.onstop = async () => {
        stream.getTracks().forEach(track => track.stop());
        streamRef.current = null;
        const blob = new Blob(chunks.current, { type: mediaRecorder.mimeType || "audio/webm" });
        if (!blob.size) { setError("Не удалось получить аудиозапись."); return; }
        const local = URL.createObjectURL(blob);
        setPreviewUrl(old => { if (old) URL.revokeObjectURL(old); return local; });
        const durationMs = Math.max(100, Math.round(performance.now() - startedAt.current));
        setUploading(true);
        try {
          const form = new FormData();
          form.append("file", blob, "dubbing-take." + (blob.type.includes("mp4") ? "m4a" : blob.type.includes("ogg") ? "ogg" : "webm"));
          form.append("durationMs", String(durationMs));
          form.append("lineId", line.id);
          const response = await fetch("/api/v1/rooms/" + encodeURIComponent(roomCode) + "/dubbing/recordings", {
            method: "POST", credentials: "include", body: form
          });
          if (!response.ok) {
            const body = await response.json().catch(() => ({}));
            throw new Error(body.error ?? "Не удалось загрузить запись.");
          }
          const take = await response.json() as { id: string; durationMs: number };
          send("dubbing.recording.submit", { mediaAssetId: take.id, lineId: line.id, durationMs: take.durationMs });
        } catch (reason) {
          setError(reason instanceof Error ? reason.message : "Ошибка загрузки аудио");
        } finally {
          setUploading(false);
        }
      };
      mediaRecorder.start(250);
      setRecording(true);
      const player = videoRef.current;
      if (player) {
        player.currentTime = line.startMs / 1000;
        await player.play().catch(() => setError("Не удалось запустить видео. Нажми Play на видео и повтори запись."));
      }
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : "Нет доступа к микрофону.");
    }
  };

  useEffect(() => {
    if (active.phase !== "recording" || active.paused || !line || recording) return;
    const player = videoRef.current;
    if (!player) return;
    const startAt = line.startMs / 1000;
    if (Math.abs(player.currentTime - startAt) > 0.4) player.currentTime = startAt;
    void player.play().catch(() => undefined);
  }, [active.phase, active.scene.id, line?.id, active.paused]);

  useEffect(() => {
    if (active.paused) {
      videoRef.current?.pause();
      pauseStemPlayback();
    }
  }, [active.paused]);

  useEffect(() => () => {
    streamRef.current?.getTracks().forEach(track => track.stop());
    if (previewUrl) URL.revokeObjectURL(previewUrl);
  }, [previewUrl]);

  const composeAll = async () => {
    setComposing(true);
    setComposeError("");
    try {
      const next: Record<number, string> = {};
      for (const scene of completedScenes) {
        const response = await fetch("/api/v1/rooms/" + encodeURIComponent(roomCode) + "/dubbing/renders/" + scene.index, {
          method: "POST", credentials: "include"
        });
        if (!response.ok) {
          const body = await response.json().catch(() => ({}));
          throw new Error(body.error ?? "Не удалось собрать сцену " + (scene.index + 1));
        }
        await response.json();
        next[scene.index] = "/api/v1/rooms/" + encodeURIComponent(roomCode) + "/dubbing/renders/" + scene.index;
        setRenderUrls(current => ({ ...current, ...next }));
      }
    } catch (reason) {
      setComposeError(reason instanceof Error ? reason.message : "Ошибка сведения аудио");
    } finally {
      setComposing(false);
    }
  };

  const toggleRole = (roleId: string, checked: boolean) => {
    setDraftRoleIds(current => checked
      ? [...current, roleId]
      : current.filter(id => id !== roleId));
  };

  return <main className={"dubbing-session " + (me.isBigScreen ? "is-big-screen" : "is-controller")}>
    <header className="dubbing-header">
      <div><div className="eyebrow">OKPARTY · ДУБЛЯЖ</div><h1>{active.phase === "completed" ? "Премьера состоялась" : active.scene.title}</h1></div>
      <span className="dubbing-phase">{active.phase === "role-selection" ? "Распределение персонажей" : active.phase === "recording" ? "Запись дубляжа" : "Результаты"}</span>
    </header>

    {active.phase !== "completed" && <>
      <section className="dubbing-stage">
        <div className="dubbing-video dubbing-game-video">
          <video
            ref={videoRef}
            src={video}
            controls
            playsInline
            preload="metadata"
            muted={hasSeparatedAudio}
            onPlay={syncStemPlayback}
            onPause={pauseStemPlayback}
            onSeeked={syncStemPlayback}
            onTimeUpdate={event => {
              const currentMs = Math.round(event.currentTarget.currentTime * 1000);
              setVideoTimeMs(currentMs);
              syncStemPlayback();
              if (active.phase === "recording" && line && currentMs >= line.endMs) {
                event.currentTarget.pause();
                if (recording) stopRecording();
              }
            }}
          />
          {backgroundAudioUrl && <audio ref={backgroundAudioRef} src={backgroundAudioUrl} preload="auto"/>}
          {dialogueAudioUrl && <audio ref={dialogueAudioRef} src={dialogueAudioUrl} preload="auto"/>}
          <div className="dubbing-subtitle-overlay" aria-live="polite">
            {line && videoTimeMs >= line.startMs && videoTimeMs <= line.endMs
              ? <><span>{roleForLine?.name ?? "Персонаж"}</span><strong>{line.text}</strong></>
              : <span className="dubbing-subtitle-placeholder">Ожидаем следующую реплику</span>}
          </div>
        </div>
        {(backgroundAudioUrl || dialogueAudioUrl) ? <div className="dubbing-stem-controls">
          <strong>Звук сцены</strong>
          {backgroundAudioUrl && <label><input type="checkbox" checked={playBackgroundStem} onChange={event => setPlayBackgroundStem(event.target.checked)}/> Фон и эффекты</label>}
          {dialogueAudioUrl && <label><input type="checkbox" checked={playDialogueStem} onChange={event => setPlayDialogueStem(event.target.checked)}/> Оригинальные голоса</label>}
          <small>Видео приглушено: воспроизводятся отдельные дорожки, синхронизированные с изображением.</small>
        </div> : <small className="dubbing-audio-warning">Сцена пока звучит из исходного видео. Этот смешанный звук нужен только для ориентира и не попадёт в финальный микс. Для сохранения музыки и эффектов добавь отдельный stem фона в конструкторе.</small>}

        {active.phase === "role-selection" ? <section className="dubbing-role-panel">
          {active.participationMode === "by-role" ? <div className="eyebrow">РАСПРЕДЕЛЕНИЕ ПЕРСОНАЖЕЙ</div> : <div className="eyebrow">ПОДГОТОВКА СЕССИИ</div>}
          <h2>{active.participationMode === "by-role" ? "Выбери своих персонажей" : "Готовимся к озвучке"}</h2>
          {active.participationMode === "by-role" ? <>
            <p>Отметь одного или нескольких персонажей. Один участник может забрать сразу несколько ролей.</p>
            <div className="dubbing-role-list">
              {active.scene.roles.map(role => {
                const owners = active.members.filter(member => member.roleIds.includes(role.id) && member.memberId !== me.memberId);
                const taken = owners.length > 0 && !active.allowDuplicateRoles;
                return <label key={role.id} className={selected.has(role.id) ? "selected" : ""}>
                  <input type="checkbox" checked={selected.has(role.id)} disabled={busy || !canPlay || taken}
                    onChange={event => toggleRole(role.id, event.target.checked)}/>
                  <span><strong>{role.name}</strong><small>{selected.has(role.id) ? "Выбрано тобой" : owners.length ? "Выбрано: " + owners.map(x => x.displayName).join(", ") : "Свободный персонаж"}</small></span>
                </label>;
              })}
            </div>
            <button className="button primary" disabled={busy || !canPlay || draftRoleIds.length === 0}
              onClick={() => send("dubbing.roles.select", { roleIds: draftRoleIds })}>
              <Check size={15}/> Сохранить мои роли
            </button>
          </> : <>
            <p>Ведущий будет открывать реплики по очереди. На каждой реплике можно будет записать свой дубль.</p>
          </>}
          {active.participationMode === "by-role" && <div className="dubbing-assignment-summary">
            <strong><Users size={15}/> Участники и персонажи</strong>
            {active.members.map(member => {
              const names = member.roleIds.map(id => active.scene.roles.find(role => role.id === id)?.name).filter(Boolean);
              return <div key={member.memberId}><span>{member.displayName}{member.memberId === me.memberId ? " · ты" : ""}</span><small>{names.length ? names.join(", ") : "Роли ещё не выбраны"}</small></div>;
            })}
          </div>}
          {isHost && <button className="button primary dubbing-begin-button"
            disabled={busy || (active.participationMode === "by-role" && missingRoles.length > 0)}
            onClick={() => send("dubbing.host.begin")}>
            Начать озвучку <Play size={15}/>
          </button>}
          {isHost && active.participationMode === "by-role" && missingRoles.length > 0 &&
            <small className="dubbing-audio-warning">Нужно распределить персонажей с репликами: {missingRoles.map(id => active.scene.roles.find(role => role.id === id)?.name ?? id).join(", ")}.</small>}
        </section> : <section className="dubbing-line-panel">
          <div className="dubbing-session-modes">
            <span>{active.performanceMode === "sequential" ? "ПО ОЧЕРЕДИ" : "ПАРАЛЛЕЛЬНО"}</span>
            <span>{active.participationMode === "by-role" ? "ПО ПЕРСОНАЖАМ" : "ПО РЕПЛИКАМ"}</span>
          </div>
          {active.performanceMode === "parallel" && <label className="dubbing-parallel-line-picker">
            <span>Выбери реплику для записи</span>
            <select value={line?.id ?? ""} disabled={recording || uploading || busy} onChange={event => setSelectedLineId(event.target.value)}>
              {active.scene.lines.map((item, index) => <option key={item.id} value={item.id}>{index + 1}. {active.scene.roles.find(role => role.id === item.roleId)?.name ?? "Персонаж"} — {item.text}</option>)}
            </select>
          </label>}
          <div className="eyebrow">РЕПЛИКА {lineNumber} / {displayedLineCount}</div>
          {line ? <>
            <h2>{line.text}</h2>
            <p>{roleForLine?.name ?? "Персонаж"} · {(line.startMs / 1000).toFixed(2)}–{(line.endMs / 1000).toFixed(2)} сек</p>
            {active.performanceMode === "sequential" && <div className="dubbing-turn-indicator">
              <span>Сейчас ход</span><strong>{activeActor?.displayName ?? "Участник"}</strong>
            </div>}
            <div className="dubbing-recorder">
              <div className="dubbing-recorder-heading"><Mic size={17}/><strong>Твоя озвучка</strong><span>{myLineTakes.length ? "Записей: " + myLineTakes.length : "Пока нет записи"}</span></div>
              {previewUrl && <audio controls src={previewUrl}/>}
              <div className="dubbing-host-controls">
                <button className="button primary" disabled={busy || uploading || recording || !canRecord}
                  onClick={() => void startRecording()}>
                  <Mic size={15}/> {myLineTakes.length ? "Переозвучить" : "Записать реплику"}
                </button>
                <button className="button secondary" disabled={!recording} onClick={stopRecording}><Square size={14}/> Стоп</button>
                {uploading && <span>Загружаем запись…</span>}
              </div>
              {!canRecord && <small className="dubbing-audio-note">{!canPlay ? "Это устройство не участвует в записи." : active.performanceMode === "sequential" && activeActor?.memberId !== me.memberId ? "Дождись своей очереди." : "Эта реплика назначена другому персонажу."}</small>}
              <small className="dubbing-audio-note"><Headphones size={13}/> Лучше использовать наушники, чтобы звук видео не попадал обратно в микрофон.</small>
            </div>
          </> : <div className="dubbing-waiting-line"><h2>Сейчас озвучивает другой участник</h2><p>Твоя роль пока не активна. Следи за сценой на общем экране.</p></div>}
          {isHost && <div className="dubbing-host-controls">
            <button className="button secondary" disabled={busy} onClick={() => send(active.paused ? "dubbing.host.resume" : "dubbing.host.pause")}>
              {active.paused ? <Play size={15}/> : <Pause size={15}/>} {active.paused ? "Продолжить" : "Пауза"}
            </button>
            {active.performanceMode === "sequential" && <button className="button primary" disabled={busy} onClick={() => send("dubbing.host.next")}>Следующая реплика <SkipForward size={15}/></button>}
            <button className="button secondary" disabled={busy} onClick={() => send("dubbing.host.finish")}>Завершить <Check size={15}/></button>
          </div>}
          {error && <div className="inline-error">{error}</div>}
        </section>}
      </section>
      <section className="dubbing-progress">
        <div className="room-catalog-section-title"><h2>Прогресс команды</h2><span>{active.progress.length} участников</span></div>
        {active.progress.map(progress => <div className="dubbing-progress-row" key={progress.memberId}>
          <div><strong>{progress.displayName}</strong><span>{progress.completedLines} реплик</span></div>
          <div className="dubbing-progress-track"><i style={{ width: progress.percentage + "%" }}/></div>
          <b>{progress.percentage}%</b>
        </div>)}
      </section>
    </>}

    {active.phase === "completed" && <section className="dubbing-results">
      <h2><Trophy size={20}/> Итоги озвучки</h2>
      <p>Последние версии дублей будут синхронизированы с таймкодами реплик. Фоновая дорожка добавляется отдельно, если она была загружена в конструкторе.</p>
      {recordings.map(take => <div className="dubbing-take" key={take.memberId + "-" + take.lineId}>
        <span>{take.displayName} · {completedScenes.flatMap(scene => scene.lines).find(item => item.id === take.lineId)?.text ?? take.lineId}</span>
        <audio controls src={"/api/v1/rooms/" + encodeURIComponent(roomCode) + "/dubbing/recordings/" + take.mediaAssetId}/>
      </div>)}
      <p><Volume2 size={15}/> Исходная смешанная аудиодорожка не используется в финальном миксе: только новые голоса и отдельный stem фона.</p>
      <button className="button primary" disabled={composing} onClick={() => void composeAll()}>
        {composing ? "Сводим аудио…" : "Собрать финальное видео"} <Play size={15}/>
      </button>
      {composeError && <div className="inline-error">{composeError}</div>}
      {completedScenes.map(scene => renderUrls[scene.index] && <div className="dubbing-final-render" key={scene.index}>
        <h3>{scene.title}</h3>
        <video controls playsInline src={renderUrls[scene.index]}/>
        <a className="button secondary" href={renderUrls[scene.index]} download={"okparty-dubbing-scene-" + (scene.index + 1) + ".mp4"}><Download size={15}/> Скачать видео</a>
      </div>)}
      <button className="button secondary" onClick={onReturnToLobby}><Check size={15}/> Вернуться в комнату</button>
    </section>}
  </main>;
}
