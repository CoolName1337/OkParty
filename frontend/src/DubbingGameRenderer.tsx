const decodedAudioCache = new Map<string, Promise<AudioBuffer>>();
async function getDecodedAudioBuffer(url: string, response: Response): Promise<AudioBuffer> {
  const cached = decodedAudioCache.get(url);
  if (cached) return cached;
  const promise = (async () => { const context = new AudioContext(); try { return await context.decodeAudioData(await response.arrayBuffer()); } finally { if (context.state !== "closed") await context.close().catch(() => undefined); } })();
  decodedAudioCache.set(url, promise);
  try { return await promise; } catch (error) { decodedAudioCache.delete(url); throw error; }
}

import { useEffect, useMemo, useRef, useState } from "react";
import { Check, ChevronLeft, ChevronRight, Download, Loader2, Mic, Play, SkipForward, Square, Trophy, Users, Volume2 } from "lucide-react";
import type { Member } from "./ui-models";

type DubbingLine = { id: string; roleId: string; text: string; startMs: number; endMs: number };
type DubbingAudioStem = { mediaAssetId: string; mediaUrl?: string };
type DubbingCommand =
  | "dubbing.roles.select" | "dubbing.host.begin" | "dubbing.recording.submit" | "dubbing.line.claim" | "dubbing.line.release" | "dubbing.recording.delete"
  | "dubbing.host.next" | "dubbing.host.previous" | "dubbing.host.finish";
type DubbingActive = {
  phase: string;
  sceneIndex: number;
  activeLineIndex: number;
  activeMemberIndex: number;
  performanceMode: "sequential" | "parallel";
  participationMode: "by-line" | "by-role";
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
  results?: { memberId: string; displayName: string; completedLines: number; percentage: number }[] | null;
  totalLineCount?: number;
  recordedLineCount?: number;
  canFinish?: boolean;
  lineStatuses?: { lineId: string; recordingOwnerMemberId?: string | null; recordingOwnerName?: string | null; claimOwnerMemberId?: string | null; claimOwnerName?: string | null }[];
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
  const [previewLineId, setPreviewLineId] = useState<string | null>(null);
  const [videoTimeMs, setVideoTimeMs] = useState(0);
  const [draftRoleIds, setDraftRoleIds] = useState<string[]>([]);
  const [selectedLineId, setSelectedLineId] = useState("");
  const [playBackgroundStem, setPlayBackgroundStem] = useState(true);
  const [playDialogueStem, setPlayDialogueStem] = useState(true);
  const [originalVolume, setOriginalVolume] = useState(0.45);
  const [originalWaveform, setOriginalWaveform] = useState<number[]>([]);
  const [takeWaveform, setTakeWaveform] = useState<number[]>([]);
  const waveformPlayheadRef = useRef<HTMLDivElement | null>(null);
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
  const audioContextRef = useRef<AudioContext | null>(null);
  const analyserRef = useRef<AnalyserNode | null>(null);
  const gainRef = useRef<GainNode | null>(null);
  const takeAudioRef = useRef<HTMLAudioElement | null>(null);
  const takePlaybackFrameRef = useRef(0);
  const preservePreviewAfterTakeRef = useRef(false);

  const myRoles = active.members.find(x => x.memberId === me.memberId)?.roleIds ?? [];
  const myRoleKey = myRoles.join("|");
  useEffect(() => setDraftRoleIds(myRoles), [me.memberId, myRoleKey, active.phase]);
  const selected = useMemo(() => new Set(draftRoleIds), [draftRoleIds]);
  const canPlay = active.members.some(x => x.memberId === me.memberId);
  useEffect(() => {
    setSelectedLineId(active.activeLine?.id ?? active.scene.lines[0]?.id ?? "");
  }, [active.scene.id, active.phase, active.activeLine?.id, active.participationMode]);
  const line = active.participationMode === "by-line" || active.performanceMode === "parallel"
    ? active.scene.lines.find(item => item.id === selectedLineId)
    : active.activeLine;
  const activeActor = active.members[active.activeMemberIndex];
  const roleForLine = line ? active.scene.roles.find(role => role.id === line.roleId) : undefined;
  const currentLineIndex = active.scene.lines.findIndex(item => item.id === line?.id);
  const lineStatus = line ? active.lineStatuses?.find(item => item.lineId === line.id) : undefined;
  const sequentialActiveLineId = active.scene.lines[active.activeLineIndex]?.id;
  const sequentialLineRecorded = Boolean(sequentialActiveLineId && active.lineStatuses?.some(item =>
    item.lineId === sequentialActiveLineId && item.recordingOwnerMemberId));
  const lineClaimedByMe = lineStatus?.claimOwnerMemberId === me.memberId;
  const lineRecordedByMe = lineStatus?.recordingOwnerMemberId === me.memberId;
  const canRecord = Boolean(canPlay && line && (active.participationMode !== "by-role" || myRoles.includes(line.roleId)) && (active.participationMode !== "by-role" || active.performanceMode !== "sequential" || activeActor?.memberId === me.memberId) && (active.participationMode !== "by-line" || lineClaimedByMe));
  const video = active.scene.video.mediaUrl ?? "/api/v1/media/" + active.scene.video.mediaAssetId + "/file";
  const backgroundAudioUrl = active.scene.audio?.background?.mediaUrl;
  const dialogueAudioUrl = active.scene.audio?.dialogue?.mediaUrl;
  const hasDialogueStem = Boolean(dialogueAudioUrl);
  const backgroundVolume = Math.max(0, Math.min(1, active.scene.audio?.backgroundVolume ?? 0.85));
  const lineTake = line ? [...active.myRecordings].reverse().find(item => item.lineId === line.id) : undefined;
  const lineTakeUrl = previewLineId === line?.id && previewUrl ? previewUrl : lineTake
    ? "/api/v1/rooms/" + encodeURIComponent(roomCode) + "/dubbing/recordings/" + lineTake.mediaAssetId
    : null;
  const completedScenes = active.scenes ?? [{
    index: active.sceneIndex, id: active.scene.id, title: active.scene.title,
    video: active.scene.video, audio: active.scene.audio, roles: active.scene.roles, lines: active.scene.lines
  }];
  const allScenesRendered = completedScenes.every(scene => Boolean(renderUrls[scene.index]));
  const assignedRoleIds = new Set(active.members.flatMap(member => member.roleIds));
  const requiredRoleIds = [...new Set(active.scene.lines.map(item => item.roleId))];
  const missingRoles = requiredRoleIds.filter(roleId => !assignedRoleIds.has(roleId));
  const lineCount = active.progress[0]?.totalLines ?? active.scene.lines.length;
  const lineNumber = line
    ? (active.participationMode === "by-role" && active.performanceMode === "sequential" ? active.activeLineIndex + 1 : active.scene.lines.findIndex(item => item.id === line.id) + 1)
    : active.activeLineIndex + 1;
  const displayedLineCount = active.performanceMode === "parallel" ? active.scene.lines.length : lineCount;

  const stopTakePlayback = () => { cancelAnimationFrame(takePlaybackFrameRef.current); takeAudioRef.current?.pause(); takeAudioRef.current = null; };
  const syncStemPlayback = () => {
    const player = videoRef.current;
    if (!player) return;
    const sync = (audio: HTMLAudioElement | null, enabled: boolean, volume: number) => {
      if (!audio) return;
      audio.volume = audio === dialogueAudioRef.current && gainRef.current ? 1 : volume;
      if (Math.abs(audio.currentTime - player.currentTime) > 0.25) audio.currentTime = player.currentTime;
      if (player.paused || !enabled) audio.pause();
      else void audio.play().catch(() => undefined);
    };
    sync(backgroundAudioRef.current, playBackgroundStem, backgroundVolume);
    sync(dialogueAudioRef.current, playDialogueStem, originalVolume);
    if (gainRef.current) gainRef.current.gain.value = originalVolume;
    if (!hasDialogueStem && player) player.volume = originalVolume;
  };
  const pauseStemPlayback = () => {
    backgroundAudioRef.current?.pause();
    dialogueAudioRef.current?.pause();
  };
  useEffect(() => {
    if (videoRef.current && !videoRef.current.paused) syncStemPlayback();
    else pauseStemPlayback();
  }, [playBackgroundStem, playDialogueStem, backgroundAudioUrl, dialogueAudioUrl, active.scene.id, originalVolume]);
  const ensureAudioGraph = async () => {
    const sourceElement = dialogueAudioRef.current ?? videoRef.current;
    if (!sourceElement) return;
    const existing = audioContextRef.current;
    if (existing && existing.state !== "closed") { if (existing.state === "suspended") await existing.resume(); return; }
    audioContextRef.current = null; analyserRef.current = null; gainRef.current = null;
    try {
      const context = new AudioContext(); const source = context.createMediaElementSource(sourceElement);
      const analyser = context.createAnalyser(); const gain = context.createGain(); analyser.fftSize = 256; gain.gain.value = originalVolume;
      source.connect(analyser); analyser.connect(gain); gain.connect(context.destination);
      audioContextRef.current = context; analyserRef.current = analyser; gainRef.current = gain; await context.resume();
    } catch { /* Playback and recording still work if visualization is unavailable. */ }
  };
  useEffect(() => {
    let cancelled = false;
    if (me.isBigScreen) return () => { cancelled = true; };
    const buildWaveform = async (url: string | null, startMs: number, endMs: number, setSamples: (samples: number[]) => void) => {
      if (!url || endMs <= startMs) { setSamples([]); return; }
      try {
        let buffer = await decodedAudioCache.get(url)!;
        if (!buffer) {
          const response = await fetch(url, { credentials: "include" });
          if (!response.ok) throw new Error("Не удалось загрузить аудио для волны");
          buffer = await getDecodedAudioBuffer(url, response);
        }
        {
          if (cancelled) return;
          const channel = buffer.getChannelData(0);
          const firstSample = Math.max(0, Math.floor(startMs / 1000 * buffer.sampleRate));
          const lastSample = Math.min(channel.length, Math.max(firstSample + 1, Math.ceil(endMs / 1000 * buffer.sampleRate)));
          const bucketCount = 144;
          const peaks = Array.from({ length: bucketCount }, (_, index) => {
            const first = firstSample + Math.floor(index * (lastSample - firstSample) / bucketCount);
            const last = Math.min(lastSample, Math.max(first + 1, firstSample + Math.floor((index + 1) * (lastSample - firstSample) / bucketCount)));
            let peak = 0;
            for (let cursor = first; cursor < last; cursor++) peak = Math.max(peak, Math.abs(channel[cursor]));
            return peak;
          });
          const maxPeak = Math.max(0.01, ...peaks);
          if (!cancelled) setSamples(peaks.map(peak => Math.max(0.025, peak / maxPeak)));
        }
      } catch { if (!cancelled) setSamples([]); }
    };
    // Keep previous waveform bars visible while the next line is decoded.
    if (line) {
      if (dialogueAudioUrl) void buildWaveform(dialogueAudioUrl, line.startMs, line.endMs, setOriginalWaveform);
      else setOriginalWaveform([]);
      void buildWaveform(lineTakeUrl, 0, lineTake?.durationMs ?? (line.endMs - line.startMs), setTakeWaveform);
    }
    return () => { cancelled = true; };
  }, [dialogueAudioUrl, video, line?.id, line?.startMs, line?.endMs, lineTakeUrl, lineTake?.durationMs, me.isBigScreen]);

  useEffect(() => {
    const player = videoRef.current;
    if (!player) return;
    let frame = 0;
    const update = () => {
      if (waveformPlayheadRef.current && line) {
        const take = takeAudioRef.current;
        const progress = take && !take.paused ? Math.max(0, Math.min(1, take.currentTime / Math.max(0.1, take.duration || (line.endMs-line.startMs)/1000))) : Math.max(0, Math.min(1, (player.currentTime * 1000 - line.startMs) / Math.max(1, line.endMs - line.startMs)));
        waveformPlayheadRef.current.style.left = (progress * 100) + "%";
      }
      if (!player.paused && !player.ended) frame = requestAnimationFrame(update);
    };
    const start = () => { cancelAnimationFrame(frame); frame = requestAnimationFrame(update); };
    const stop = () => cancelAnimationFrame(frame);
    player.addEventListener("play", start);
    takeAudioRef.current?.addEventListener("play", start);
    player.addEventListener("pause", stop);
    player.addEventListener("seeked", update);
    if (!player.paused) start();
    return () => {
      stop();
      player.removeEventListener("play", start);
      takeAudioRef.current?.removeEventListener("play", start);
      player.removeEventListener("pause", stop);
      player.removeEventListener("seeked", update);
    };
  }, [line?.id, line?.startMs, line?.endMs, active.phase]);

  const stopRecording = () => {
    preservePreviewAfterTakeRef.current = true;
    videoRef.current?.pause();
    pauseStemPlayback();
    if (recorder.current && recorder.current.state !== "inactive") {
      recorder.current.stop();
      setRecording(false);
    }
  };

  const startRecording = async () => {
    if (!line || !canRecord) return;
    stopTakePlayback();
    setError("");
    if (!window.isSecureContext) { setError("Для доступа к микрофону открой OkParty по HTTPS или на localhost. Браузеры блокируют запись на обычном HTTP."); return; }
    if (!navigator.mediaDevices?.getUserMedia) { setError("Браузер не предоставил доступ к микрофону. Проверь разрешение микрофона для сайта."); return; }
    if (typeof window.MediaRecorder === "undefined") { setError("Этот браузер не поддерживает MediaRecorder. Обнови браузер или используй Chrome, Edge либо Firefox."); return; }
    try {
      // Dubbing records a voice while the source video/dialogue is playing.
      // Browser AEC can mistake the source dialogue for echo and suppress parts
      // of the actor's voice, so capture a clean/raw microphone signal instead.
      const stream = await navigator.mediaDevices.getUserMedia({
        audio: {
          echoCancellation: false,
          noiseSuppression: false,
          autoGainControl: false,
          channelCount: { ideal: 1 },
          sampleRate: { ideal: 48000 }
        }
      });
      streamRef.current = stream;
      const audioTrack = stream.getAudioTracks()[0];
      if (audioTrack) {
        audioTrack.contentHint = "speech";
        console.info("[OkParty] Dubbing microphone settings", audioTrack.getSettings());
      }
      chunks.current = [];
      await ensureAudioGraph();
      const mimeType = recorderMime();
      const mediaRecorder = new MediaRecorder(stream, {
        ...(mimeType ? { mimeType } : {}),
        audioBitsPerSecond: 160000
      });
      recorder.current = mediaRecorder;
      startedAt.current = performance.now();
      mediaRecorder.ondataavailable = event => { if (event.data.size) chunks.current.push(event.data); };
      mediaRecorder.onerror = event => {
        const detail = (event as Event & { error?: DOMException }).error;
        setError(detail?.message ? "Ошибка записи микрофона: " + detail.message : "Браузер прервал запись микрофона.");
        if (mediaRecorder.state !== "inactive") mediaRecorder.stop();
      };
      mediaRecorder.onstop = async () => {
        stream.getTracks().forEach(track => track.stop());
        streamRef.current = null;
        const blob = new Blob(chunks.current, { type: mediaRecorder.mimeType || "audio/webm" });
        if (!blob.size) { setError("Не удалось получить аудиозапись."); return; }
        const local = URL.createObjectURL(blob);
        setPreviewLineId(line.id);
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
      // Collect one continuous take and flush it once on stop. Short periodic
      // slices are unnecessary for these short dialogue lines and can add
      // avoidable encoder/container edge cases on some browsers.
      mediaRecorder.start();
      setRecording(true);
      const player = videoRef.current;
      if (player) {
        player.muted = hasDialogueStem;
        player.volume = hasDialogueStem ? 1 : originalVolume;
        player.currentTime = line.startMs / 1000;
        await player.play().catch(() => setError("Не удалось запустить видео. Нажми Play на видео и повтори запись."));
      }
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : "Нет доступа к микрофону.");
    }
  };

  useEffect(() => {
    if (me.isBigScreen || active.phase !== "recording" || active.paused || !line || recording) return;
    if (preservePreviewAfterTakeRef.current) { preservePreviewAfterTakeRef.current = false; return; }
    const player = videoRef.current;
    if (!player) return;
    const startAt = line.startMs / 1000;
    if (Math.abs(player.currentTime - startAt) > 0.4) player.currentTime = startAt;
    void player.play().catch(() => undefined);
  }, [active.phase, active.scene.id, line?.id, active.paused, me.isBigScreen]);

  useEffect(() => {
    if (active.paused) {
      videoRef.current?.pause();
      pauseStemPlayback();
    }
  }, [active.paused]);

  useEffect(() => {
    return () => { if (previewUrl) URL.revokeObjectURL(previewUrl); };
  }, [previewUrl]);

  useEffect(() => { stopTakePlayback(); }, [line?.id]);

  useEffect(() => () => {
    stopTakePlayback();
    streamRef.current?.getTracks().forEach(track => track.stop());
    const context = audioContextRef.current;
    audioContextRef.current = null;
    if (context && context.state !== "closed") void context.close();
  }, []);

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
          throw new Error(body.error ?? "Не удалось запустить сборку сцены " + (scene.index + 1));
        }
        const job = await response.json() as { id: string; status: string };
        let status = job.status;
        let pollDelayMs = 2000;
        const pollDeadline = Date.now() + 10 * 60 * 1000;
        while (status === "queued" || status === "processing") {
          if (Date.now() >= pollDeadline) throw new Error("Сборка видео занимает слишком много времени. Попробуй проверить результат позже.");
          await new Promise(resolve => window.setTimeout(resolve, pollDelayMs));
          const statusResponse = await fetch("/api/v1/rooms/" + encodeURIComponent(roomCode) + "/dubbing/renders/jobs/" + job.id, { credentials: "include", cache: "no-store" });
          if (!statusResponse.ok) throw new Error("Не удалось проверить статус сборки видео.");
          const current = await statusResponse.json() as { status: string; errorCode?: string };
          status = current.status;
          if (status === "failed") throw new Error(current.errorCode ?? "Не удалось собрать сцену " + (scene.index + 1));
          pollDelayMs = Math.min(10000, Math.round(pollDelayMs * 1.6));
        }
        if (status !== "completed") throw new Error("Сборка видео завершилась с неизвестным статусом.");
        next[scene.index] = "/api/v1/rooms/" + encodeURIComponent(roomCode) + "/dubbing/renders/" + scene.index;
        setRenderUrls(current => ({ ...current, ...next }));
      }
    } catch (reason) {
      setComposeError(reason instanceof Error ? reason.message : "Ошибка сведения аудио");
    } finally {
      setComposing(false);
    }
  };

  const toggleRole = (roleId: string) => {
    const next = selected.has(roleId) ? draftRoleIds.filter(id => id !== roleId) : [...draftRoleIds, roleId];
    send("dubbing.roles.select", { roleIds: next });
  };
  const roleLineCount = (roleId: string) => active.scene.lines.filter(item => item.roleId === roleId).length;
  const totalLines = active.totalLineCount ?? active.scene.lines.length;
  const recordedLines = active.recordedLineCount ?? active.progress.reduce((sum, item) => sum + item.completedLines, 0);
  const teamPercentage = Math.min(100, Math.round(recordedLines * 100 / Math.max(1, totalLines)));

  const autoComposeKey = useRef<string | null>(null);
  useEffect(() => {
    if (active.phase !== "completed") { autoComposeKey.current = null; return; }
    const key = roomCode + ":" + active.sceneIndex;
    if (autoComposeKey.current === key) return;
    autoComposeKey.current = key;
    void composeAll();
  }, [active.phase, active.sceneIndex, roomCode]);

  if (me.isBigScreen) return <main className="dubbing-session dubbing-player-layout is-big-screen">
    <header className="dubbing-player-topbar"><div className="dubbing-player-brand"><span className="dubbing-brand-mark">▣</span><strong>{active.scene.title}</strong></div><div className="dubbing-player-counter">{active.phase === "role-selection" ? "РАСПРЕДЕЛЕНИЕ РОЛЕЙ" : active.phase === "recording" ? "ХОД ОЗВУЧКИ" : "РЕЗУЛЬТАТЫ"}</div></header>
    {active.phase !== "completed" ? <section className="dubbing-bigscreen-progress">
      {active.phase === "role-selection" ? <div className="dubbing-bigscreen-heading"><span>Распределение ролей</span><strong>Выбери персонажей на телефоне</strong></div> : <div className="dubbing-bigscreen-recording"><div className="dubbing-round-progress" style={{"--progress":teamPercentage} as any}><div><strong>{teamPercentage}%</strong><small>{recordedLines}/{totalLines}</small></div></div><h2>Озвучка в процессе</h2></div>}
      {active.phase === "role-selection" && <div className="dubbing-bigscreen-assignments">{active.scene.roles.map(role => {
        const owners = active.members.filter(member => member.roleIds.includes(role.id));
        return <div key={role.id}><strong>{role.name}</strong><span>{roleLineCount(role.id)} реплик</span><small>{owners.map(owner => owner.displayName).join(", ") || "Ожидаем исполнителя"}</small></div>;
      })}</div>}
      <div className="dubbing-progress">{active.progress.map(item => <div className="dubbing-progress-row" key={item.memberId}><div><strong>{item.displayName}</strong><span>{item.completedLines}/{item.totalLines} реплик</span></div></div>)}</div>
      {active.phase === "role-selection" && isHost && <button className="button primary dubbing-begin-button" disabled={busy || (active.participationMode === "by-role" && missingRoles.length > 0)} onClick={() => send("dubbing.host.begin")}><Play size={16}/> Подтвердить роли и начать озвучку</button>}
      {active.phase === "recording" && isHost && active.canFinish && <button className="dubbing-round-play" disabled={busy} onClick={() => send("dubbing.host.finish")} aria-label="Перейти к результату"><Play fill="currentColor" size={30}/></button>}
      {active.phase === "recording" && !active.canFinish && <p className="dubbing-bigscreen-hint">Когда все реплики будут озвучены, здесь появится переход к результату.</p>}
    </section> : <section className="dubbing-results"><h2><Trophy size={20}/> Итоги озвучки</h2>{(!allScenesRendered || composing) && !composeError && <div className="dubbing-render-status"><Loader2 size={22} className="dubbing-loader"/><strong>{composing ? "Создаём финальное видео…" : "Ожидаем сборку видео…"}</strong><span>Сборка запускается автоматически при переходе к результатам.</span></div>}{composeError && <><div className="inline-error">{composeError}</div><button className="button primary" disabled={composing} onClick={() => void composeAll()}>Повторить сборку</button></>}{completedScenes.map(scene => renderUrls[scene.index] && <div className="dubbing-final-render" key={scene.index}><h3>{scene.title}</h3><video controls playsInline src={renderUrls[scene.index]}/><a className="button secondary" href={renderUrls[scene.index]} download={"okparty-dubbing-scene-" + (scene.index + 1) + ".mp4"}><Download size={15}/> Скачать видео</a></div>)}{isHost&&<button className="button secondary" onClick={onReturnToLobby}>Назад в лобби</button>}</section>}
  </main>;

  return <main className={"dubbing-session dubbing-player-layout " + (me.isBigScreen ? "is-big-screen" : "is-controller")}>
    <header className="dubbing-player-topbar"><div className="dubbing-player-brand"><span className="dubbing-brand-mark">▣</span><strong>{active.scene.title}</strong></div><div className="dubbing-player-counter">{active.phase==="recording"?`РЕПЛИКА ${lineNumber}/${displayedLineCount}`:active.phase==="role-selection"?"ПОДГОТОВКА":"РЕЗУЛЬТАТЫ"}</div><div className="dubbing-player-clock">{line?`${Math.max(0,(line.endMs-videoTimeMs)/1000).toFixed(1)} сек`:"—"}</div></header>
    {active.phase!=="completed"&&<>
      <section className="dubbing-player-stage">
        <div className="dubbing-video dubbing-game-video"><video ref={videoRef} src={video} playsInline preload="metadata" muted={hasDialogueStem} onPlay={()=>{void ensureAudioGraph();syncStemPlayback();}} onPause={pauseStemPlayback} onSeeked={syncStemPlayback} onTimeUpdate={event=>{const ms=Math.round(event.currentTarget.currentTime*1000);setVideoTimeMs(ms);syncStemPlayback();if(active.phase==="recording"&&line&&ms>=line.endMs){event.currentTarget.pause();if(recording)stopRecording();}}}/>
          {backgroundAudioUrl&&<audio ref={backgroundAudioRef} src={backgroundAudioUrl} preload="none"/>}{dialogueAudioUrl&&<audio ref={dialogueAudioRef} src={dialogueAudioUrl} preload="auto"/>}
        </div>
        <div className="dubbing-player-subtitle" aria-live="polite">{line?<><span>{roleForLine?.name??"Персонаж"}</span><strong>{line.text}</strong></>:<span>Ожидаем следующую реплику</span>}</div>
        {active.phase==="role-selection"?<section className="dubbing-role-panel"><div className="eyebrow">{active.participationMode==="by-role"?"РАСПРЕДЕЛЕНИЕ ПЕРСОНАЖЕЙ":"ПОДГОТОВКА СЕССИИ"}</div><h2>{active.participationMode==="by-role"?"Выбери своих персонажей":"Готовимся к озвучке"}</h2>
          {active.participationMode==="by-role"?<><p>Нажми на плитку персонажа, чтобы сразу взять или освободить роль. Можно выбрать несколько.</p><div className="dubbing-role-list">{active.scene.roles.map(role=>{const owners=active.members.filter(member=>member.roleIds.includes(role.id)&&member.memberId!==me.memberId);const taken=owners.length>0;const isSelected=selected.has(role.id);return <button type="button" key={role.id} className={isSelected?"selected":""} disabled={busy||!canPlay||(taken&&!isSelected)} onClick={()=>toggleRole(role.id)}><span><strong>{role.name}</strong><small>{roleLineCount(role.id)} реплик · {isSelected?"Выбрано тобой":taken?"Занято: "+owners.map(x=>x.displayName).join(", "):"Свободно"}</small></span><b>{isSelected?"✓":"＋"}</b></button>;})}</div></>:<p>Все участники смогут записывать реплики по очереди.</p>}
          {active.participationMode==="by-role"&&<div className="dubbing-assignment-summary"><strong><Users size={15}/> Участники и персонажи</strong>{active.members.map(member=><div key={member.memberId}><span>{member.displayName}{member.memberId===me.memberId?" · ты":""}</span><small>{member.roleIds.map(id=>active.scene.roles.find(role=>role.id===id)?.name).filter(Boolean).join(", ")||"Роли ещё не выбраны"}</small></div>)}</div>}
          {isHost&&<button className="button primary dubbing-begin-button" disabled={busy||(active.participationMode==="by-role"&&missingRoles.length>0)} onClick={()=>send("dubbing.host.begin")}><Play size={15}/> Начать озвучку</button>}
          {isHost&&missingRoles.length>0&&active.participationMode==="by-role"&&<small className="dubbing-audio-warning">Распределите персонажей с репликами: {missingRoles.map(id=>active.scene.roles.find(role=>role.id===id)?.name??id).join(", ")}.</small>}
        </section>:<>
          {(active.participationMode==="by-line"||active.performanceMode==="parallel")&&<label className="dubbing-parallel-line-picker"><span>{active.participationMode==="by-line"?"Выбери любую реплику":"Выбери реплику"}</span><select value={line?.id??""} disabled={recording||uploading||busy} onChange={event=>setSelectedLineId(event.target.value)}>{active.scene.lines.map((item,index)=>{const status=active.lineStatuses?.find(entry=>entry.lineId===item.id);const owner=status?.recordingOwnerName?` · озвучил: ${status.recordingOwnerName}`:status?.claimOwnerName?` · записывает: ${status.claimOwnerName}`:" · свободно";return <option key={item.id} value={item.id}>{index+1}. {active.scene.roles.find(role=>role.id===item.roleId)?.name??"Персонаж"} — {item.text}{owner}</option>;})}</select></label>}
          {active.participationMode==="by-line"&&<div className="dubbing-line-ownership">{lineStatus?.recordingOwnerMemberId?<span>Озвучил: {lineStatus.recordingOwnerName}{lineRecordedByMe?" · ты":""}</span>:lineStatus?.claimOwnerMemberId?<span>Записывает: {lineStatus.claimOwnerName}{lineClaimedByMe?" · ты":""}</span>:<span>Свободная реплика</span>}{lineStatus?.recordingOwnerMemberId===me.memberId&&<button type="button" disabled={busy||uploading||recording} onClick={()=>send("dubbing.recording.delete",{lineId:line!.id})}>Удалить запись</button>}{!lineStatus?.recordingOwnerMemberId&&<button type="button" disabled={busy||uploading||recording||(!!lineStatus?.claimOwnerMemberId&&!lineClaimedByMe)} onClick={()=>send(lineClaimedByMe?"dubbing.line.release":"dubbing.line.claim",{lineId:line!.id})}>{lineClaimedByMe?"Отказаться":"Взять реплику"}</button>}</div>}
          <section className="dubbing-player-line"><div className="dubbing-player-line-meta"><span>{roleForLine?.name??"РЕПЛИКА"}</span><span>{line?`${(line.startMs/1000).toFixed(2)} — ${(line.endMs/1000).toFixed(2)}`:""}</span></div><strong>{line?.text??"Сейчас озвучивает другой участник"}</strong>{active.participationMode==="by-role"&&active.performanceMode==="sequential"&&<small>Ход участника: {activeActor?.displayName??"—"}</small>}</section>
          <div className="dubbing-waveform" role="img" aria-label="Звуковая дорожка: оригинал голубым, запись оранжевым"><div className="dubbing-waveform-bars dubbing-waveform-original">{originalWaveform.map((peak,index)=><i key={index} style={{height:Math.max(4,peak*100)+"%"}}/>)}</div>{takeWaveform.length>0&&<div className="dubbing-waveform-bars dubbing-waveform-take">{takeWaveform.map((peak,index)=><i key={index} style={{height:Math.max(4,peak*100)+"%"}}/>)}</div>}<div className="dubbing-waveform-playhead" ref={waveformPlayheadRef}/></div>
          <div className="dubbing-stem-controls"><Volume2 size={16}/><strong>Громкость оригинала</strong><input aria-label="Громкость оригинала" type="range" min="0" max="1" step="0.05" value={originalVolume} onChange={event=>setOriginalVolume(Number(event.target.value))}/><b>{Math.round(originalVolume*100)}%</b>{backgroundAudioUrl&&<label><input type="checkbox" checked={playBackgroundStem} onChange={event=>setPlayBackgroundStem(event.target.checked)}/> Фон и эффекты</label>}{dialogueAudioUrl&&<label><input type="checkbox" checked={playDialogueStem} onChange={event=>setPlayDialogueStem(event.target.checked)}/> Голоса</label>}</div>
          <div className="dubbing-player-actions">{active.participationMode==="by-role"&&active.performanceMode==="sequential"&&isHost&&<button className="dubbing-action-nav" disabled={busy||recording||uploading||active.activeLineIndex<=0} onClick={()=>send("dubbing.host.previous")}><ChevronLeft size={17}/> НАЗАД</button>}{(active.participationMode==="by-line"||active.performanceMode==="parallel")&&<button className="dubbing-action-nav" disabled={!line||recording||uploading||busy||currentLineIndex<=0} onClick={()=>setSelectedLineId(active.scene.lines[Math.max(0,currentLineIndex-1)].id)}><ChevronLeft size={17}/> НАЗАД</button>}<button className="dubbing-action-original" disabled={!line||busy||recording||uploading} onClick={()=>{const player=videoRef.current;if(!player||!line)return;stopTakePlayback();pauseStemPlayback();void ensureAudioGraph();player.currentTime=line.startMs/1000;void player.play().catch(()=>undefined);}}><Play size={16}/> ОРИГИНАЛ</button><button className="dubbing-action-record" disabled={busy||uploading||(!recording&&!canRecord)} onClick={()=>recording?stopRecording():void startRecording()}>{recording?<><Square size={16}/> ОСТАНОВИТЬ</>:<><Mic size={16}/> ЗАПИСАТЬ</>}</button><button className="dubbing-action-take" disabled={!lineTakeUrl||recording||uploading||busy} onClick={()=>{const player=videoRef.current;if(!player||!line)return;pauseStemPlayback();stopTakePlayback();player.muted=true;player.currentTime=line.startMs/1000;const audio=new Audio(lineTakeUrl!);takeAudioRef.current=audio;audio.currentTime=0;audio.onended=()=>{cancelAnimationFrame(takePlaybackFrameRef.current);player.pause();player.muted=hasDialogueStem;if(waveformPlayheadRef.current)waveformPlayheadRef.current.style.left="0%";};audio.ontimeupdate=()=>{if(takeAudioRef.current!==audio)return;const target=line.startMs/1000+audio.currentTime;if(Math.abs(player.currentTime-target)>.18)player.currentTime=target;};void Promise.all([audio.play(),player.play()]).then(()=>{const tick=()=>{if(takeAudioRef.current!==audio||audio.paused)return;if(waveformPlayheadRef.current){const p=Math.max(0,Math.min(1,audio.currentTime/Math.max(.1,audio.duration||(line.endMs-line.startMs)/1000)));waveformPlayheadRef.current.style.left=(p*100)+"%";}takePlaybackFrameRef.current=requestAnimationFrame(tick);};tick();}).catch(()=>{audio.pause();player.pause();player.muted=hasDialogueStem;setError("Не удалось воспроизвести запись этой реплики.");});}}><Play size={15}/> МОЙ ДУБЛЬ</button>{active.participationMode==="by-role"&&active.performanceMode==="sequential"&&isHost&&<button className="dubbing-action-next" disabled={busy||recording||uploading||!sequentialLineRecorded||active.activeLineIndex>=active.scene.lines.length-1} onClick={()=>send("dubbing.host.next")}><SkipForward size={16}/> ВПЕРЁД</button>}{(active.participationMode==="by-line"||active.performanceMode==="parallel")&&<button className="dubbing-action-nav" disabled={!line||recording||uploading||busy||currentLineIndex>=active.scene.lines.length-1} onClick={()=>setSelectedLineId(active.scene.lines[Math.min(active.scene.lines.length-1,currentLineIndex+1)].id)}><ChevronRight size={17}/> ВПЕРЁД</button>}</div>
          <div className="dubbing-player-footer"><span>{active.progress.find(item=>item.memberId===me.memberId)?.completedLines??0}/{active.progress.find(item=>item.memberId===me.memberId)?.totalLines??totalLines} реплик</span>{uploading&&<span>Сохраняем запись…</span>}</div>
        </>}
        {error&&<div className="inline-error">{error}</div>}
      </section>
      <section className="dubbing-progress dubbing-team-progress-numeric"><div className="room-catalog-section-title"><h2>Прогресс команды</h2><strong>{recordedLines}/{totalLines}</strong></div></section>{isHost&&active.canFinish&&<button className="button primary dubbing-finish-button" disabled={busy||recording||uploading} onClick={()=>send("dubbing.host.finish")}><Check size={16}/> Перейти к результату</button>}
    </>}
    {active.phase==="completed"&&<section className="dubbing-results"><h2><Trophy size={20}/> Итоги озвучки</h2><p>Финальная дорожка содержит новые голоса и отдельный stem фона, если он загружен.</p>{(!allScenesRendered || composing) && !composeError && <div className="dubbing-render-status"><Loader2 size={22} className="dubbing-loader"/><strong>{composing ? "Создаём финальное видео…" : "Ожидаем сборку видео…"}</strong><span>Сборка выполняется в фоне.</span></div>}{composeError&&<><div className="inline-error">{composeError}</div><button className="button primary" disabled={composing} onClick={()=>void composeAll()}>Повторить сборку <Play size={15}/></button></>}{completedScenes.map(scene=>renderUrls[scene.index]&&<div className="dubbing-final-render" key={scene.index}><h3>{scene.title}</h3><video controls playsInline src={renderUrls[scene.index]} /><a className="button secondary" href={renderUrls[scene.index]} download={"okparty-dubbing-scene-"+(scene.index+1)+".mp4"}><Download size={15}/> Скачать видео</a></div>)}{isHost&&<button className="button secondary" onClick={onReturnToLobby}>Назад в лобби</button>}</section>}
  </main>;
}
