import { useEffect, useMemo, useRef, useState } from "react";
import { ArrowLeft, Plus, Search, Trash2, X, Clock3, Play, UserRound } from "lucide-react";
import type { Account, ContentItem, MediaAssetReference } from "./ui-models";
import MediaAssetPicker from "./MediaAssetPicker";

type LineDraft = { id: string; roleId: string; text: string; startMs: number; endMs: number };
type RoleDraft = { id: string; name: string };
type SceneDraft = { id: string; title: string; previewImage?: string; video: MediaAssetReference[]; backgroundAudio: MediaAssetReference[]; dialogueAudio: MediaAssetReference[]; backgroundVolume: number; roles: RoleDraft[]; lines: LineDraft[] };
type DubbingDocument = { item: ContentItem; payload: { scene?: any; scenes?: any[] } };

const id = () => globalThis.crypto?.randomUUID?.() ?? Math.random().toString(36).slice(2);
const blankScene = (): SceneDraft => {
  const roleId = id();
  return {
    id: id(),
    title: "Новая сцена",
    video: [],
    backgroundAudio: [],
    dialogueAudio: [],
    backgroundVolume: 0.85,
    roles: [{ id: roleId, name: "Персонаж 1" }],
    lines: [{ id: id(), roleId, text: "", startMs: 0, endMs: 1500 }]
  };
};
const req = async <T,>(path: string, init?: RequestInit): Promise<T> => {
  const response = await fetch(path, {
    ...init,
    credentials: "include",
    headers: { "Content-Type": "application/json", ...init?.headers }
  });
  if (!response.ok) {
    let message = "Не удалось сохранить сцену";
    try { const body = await response.json(); message = body.title ?? body.error ?? message; } catch { /* no response body */ }
    throw new Error(message);
  }
  return response.json() as Promise<T>;
};
const clampTime = (value: number, duration: number) => Math.max(0, Math.min(Math.round(value), duration || 60 * 60 * 1000));

export default function DubbingContentStudio({
  account, onBack, initialItemId
}: { account: Account | null; onBack: () => void; initialItemId?: string | null }) {
  const [title, setTitle] = useState("");
  const [description, setDescription] = useState("");
  const [scene, setScene] = useState<SceneDraft>(blankScene);
  const [editingId, setEditingId] = useState<string | null>(null);
  const [version, setVersion] = useState(1);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [legacyNotice, setLegacyNotice] = useState("");
  const [search, setSearch] = useState("");
  const [roleFilter, setRoleFilter] = useState("all");
  const [playbackMs, setPlaybackMs] = useState(0);
  const playbackEndMs = useRef<number | null>(null);
  const videoRef = useRef<HTMLVideoElement | null>(null);

  const videoDuration = videoRef.current?.duration ?? Number.NaN;
  const durationMs = Number.isFinite(videoDuration) ? Math.max(1000, Math.round(videoDuration * 1000)) : 60 * 60 * 1000;
  const filteredLines = useMemo(() => {
    const query = search.trim().toLocaleLowerCase();
    return scene.lines.filter(line => {
      const role = scene.roles.find(item => item.id === line.roleId);
      const matchesRole = roleFilter === "all" || line.roleId === roleFilter;
      const matchesSearch = !query || line.text.toLocaleLowerCase().includes(query) ||
        (role?.name ?? "").toLocaleLowerCase().includes(query);
      return matchesRole && matchesSearch;
    });
  }, [scene.lines, scene.roles, search, roleFilter]);

  useEffect(() => {
    if (!account || !initialItemId) return;
    let cancelled = false;
    setBusy(true);
    req<DubbingDocument>("/api/v1/content/" + initialItemId)
      .then(document => {
        if (cancelled) return;
        const legacyScenes = document.payload.scenes ?? [];
        const saved = document.payload.scene ?? legacyScenes[0];
        if (!saved) throw new Error("Сохранённая сцена не найдена");
        setEditingId(initialItemId);
        setVersion(document.item.currentVersion);
        setTitle(saved.title ?? document.item.title);
        setDescription(document.item.description ?? "");
        setScene({
          id: saved.id,
          title: saved.title ?? document.item.title,
          previewImage: typeof saved.previewImage === "string" ? saved.previewImage : undefined,
          video: [{ mediaAssetId: saved.video.mediaAssetId, contentType: "video/mp4", fileName: "Исходное видео" }],
          backgroundAudio: (saved.audio?.background?.mediaAssetId ?? saved.audio?.backgroundMediaAssetId) ? [{ mediaAssetId: saved.audio?.background?.mediaAssetId ?? saved.audio?.backgroundMediaAssetId, contentType: "audio/wav", fileName: "Фон / музыка / эффекты" }] : [],
          dialogueAudio: (saved.audio?.dialogue?.mediaAssetId ?? saved.audio?.dialogueMediaAssetId) ? [{ mediaAssetId: saved.audio?.dialogue?.mediaAssetId ?? saved.audio?.dialogueMediaAssetId, contentType: "audio/wav", fileName: "Оригинальные голоса" }] : [],
          backgroundVolume: Number(saved.audio?.backgroundVolume ?? 0.85),
          roles: saved.roles ?? [],
          lines: (saved.lines ?? []).map((line: LineDraft) => ({ ...line }))
        });
        if (legacyScenes.length > 1) {
          setLegacyNotice("Это старая версия материала с несколькими сценами. Загружена первая; исходная версия контента сохранена.");
        }
      })
      .catch(reason => setError(reason instanceof Error ? reason.message : "Ошибка загрузки сцены"))
      .finally(() => { if (!cancelled) setBusy(false); });
    return () => { cancelled = true; };
  }, [account, initialItemId]);

  const patchScene = (patch: Partial<SceneDraft>) => setScene(current => ({ ...current, ...patch }));
  const renameRole = (roleId: string, name: string) => setScene(current => ({ ...current, roles: current.roles.map(role => role.id === roleId ? { ...role, name } : role) }));
  const patchLine = (lineId: string, patch: Partial<LineDraft>) =>
    patchScene({ lines: scene.lines.map(line => line.id === lineId ? { ...line, ...patch } : line) });
  const captureTime = (lineId: string, field: "startMs" | "endMs") => {
    const value = Math.max(0, Math.round((videoRef.current?.currentTime ?? 0) * 1000));
    const line = scene.lines.find(item => item.id === lineId);
    if (!line) return;
    if (field === "startMs") patchLine(lineId, { startMs: Math.min(value, line.endMs || value) });
    else patchLine(lineId, { endMs: Math.max(value, line.startMs) });
  };
  const jumpTo = (line: LineDraft) => {
    const video = videoRef.current;
    if (!video) return;
    const startMs = clampTime(line.startMs, durationMs);
    playbackEndMs.current = Math.max(startMs, clampTime(line.endMs, durationMs));
    video.currentTime = startMs / 1000;
    setPlaybackMs(startMs);
    void video.play().catch(() => setError("Не удалось запустить видео. Проверь разрешение на воспроизведение."));
  };
  const addLine = () => {
    const currentMs = Math.round((videoRef.current?.currentTime ?? 0) * 1000);
    patchScene({ lines: [...scene.lines, {
      id: id(), roleId: scene.roles[0]?.id ?? "", text: "",
      startMs: currentMs, endMs: currentMs + 1500
    }] });
  };
  const addRole = () => {
    if (scene.roles.length >= 32) return;
    patchScene({ roles: [...scene.roles, { id: id(), name: "Новый персонаж" }] });
  };
  const removeRole = (roleId: string) => {
    if (scene.roles.length <= 1) return;
    const nextRoles = scene.roles.filter(role => role.id !== roleId);
    const fallback = nextRoles[0].id;
    patchScene({
      roles: nextRoles,
      lines: scene.lines.map(line => line.roleId === roleId ? { ...line, roleId: fallback } : line)
    });
  };
  const reset = () => {
    setTitle("");
    setDescription("");
    setScene(blankScene());
    setEditingId(null);
    setVersion(1);
    setError("");
    setLegacyNotice("");
    setSearch("");
    setRoleFilter("all");
    setPlaybackMs(0);
  };
  const capturePreviewFrame = async (): Promise<string | null> => {
    const assetId = scene.video[0]?.mediaAssetId;
    if (!assetId) return null;
    const video = document.createElement("video");
    video.preload = "auto";
    video.muted = true;
    video.playsInline = true;
    video.src = scene.video[0].mediaUrl ?? "/api/v1/media/" + assetId + "/file";
    await new Promise<void>((resolve, reject) => {
      video.onloadeddata = () => resolve();
      video.onerror = () => reject(new Error("Не удалось подготовить превью видео."));
      video.load();
    });
    try {
      if (video.currentTime !== 0) {
        video.currentTime = 0;
        await new Promise<void>((resolve, reject) => {
          video.onseeked = () => resolve();
          video.onerror = () => reject(new Error("Не удалось перейти к первому кадру видео."));
        });
      }
      const scale = Math.min(1, 360 / Math.max(1, video.videoWidth), 240 / Math.max(1, video.videoHeight));
      const canvas = document.createElement("canvas");
      canvas.width = Math.max(1, Math.round(video.videoWidth * scale));
      canvas.height = Math.max(1, Math.round(video.videoHeight * scale));
      const context = canvas.getContext("2d");
      if (!context) return null;
      context.drawImage(video, 0, 0, canvas.width, canvas.height);
      return canvas.toDataURL("image/jpeg", 0.72);
    } finally {
      video.removeAttribute("src");
      video.load();
    }
  };

  const save = async () => {
    if (!title.trim()) { setError("Укажи название сцены."); return; }
    if (!scene.title.trim() || !scene.video[0]?.mediaAssetId || !scene.roles.length ||
        !scene.lines.length || scene.lines.some(line =>
          !line.text.trim() || !scene.roles.some(role => role.id === line.roleId) ||
          line.startMs < 0 || line.endMs < line.startMs)) {
      setError("Нужны видео, роли и заполненные реплики с корректными таймкодами.");
      return;
    }
    setBusy(true);
    setError("");
    try {
      let capturedPreview: string | null = null;
      try { capturedPreview = await capturePreviewFrame(); }
      catch { capturedPreview = null; }
      // Keep an existing poster if the browser cannot decode the source video this time.
      const previewImage = capturedPreview ?? scene.previewImage ?? null;
      const payload = {
        title: title.trim(),
        description: description.trim() || null,
        payload: {
          scene: {
            id: scene.id,
            title: title.trim(),
            ...(previewImage ? { previewImage } : {}),
            video: { mediaAssetId: scene.video[0].mediaAssetId },
            audio: {
              background: scene.backgroundAudio[0] ? { mediaAssetId: scene.backgroundAudio[0].mediaAssetId } : null,
              dialogue: scene.dialogueAudio[0] ? { mediaAssetId: scene.dialogueAudio[0].mediaAssetId } : null,
              backgroundVolume: scene.backgroundVolume
            },
            roles: scene.roles,
            lines: scene.lines
          }
        }
      };
      if (editingId) {
        await req("/api/v1/content/" + editingId, {
          method: "PUT", body: JSON.stringify({ ...payload, expectedVersion: version })
        });
      } else {
        await req("/api/v1/content", {
          method: "POST", body: JSON.stringify({ contentTypeId: "dubbing.scenes", ...payload })
        });
      }
      reset();
      onBack();
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : "Ошибка сохранения");
    } finally {
      setBusy(false);
    }
  };

  const activeSubtitle = scene.lines.find(line =>
    playbackMs >= line.startMs && playbackMs <= (line.endMs > line.startMs ? line.endMs : line.startMs + 1500));
  const subtitleRole = activeSubtitle && scene.roles.find(role => role.id === activeSubtitle.roleId);

  if (!account) return (
    <main className="studio-wrap dubbing-studio">
      <button className="back-link" onClick={onBack}><ArrowLeft size={16}/> Назад</button>
      <section className="studio-login"><h2>Нужен аккаунт OkParty</h2><p>Сохранять собственные сцены можно после входа.</p></section>
    </main>
  );

  return (
    <main className="studio-wrap dubbing-studio">
      <button className="back-link" onClick={() => { reset(); onBack(); }}><ArrowLeft size={16}/> Назад в Studio</button>
      <header className="studio-heading">
        <div>
          <div className="eyebrow">DUBBING BUILDER</div>
          <h1>Конструктор <em>дубляжа.</em></h1>
          <p>Добавь видео, персонажей и реплики с точными таймкодами.</p>
        </div>
      </header>

      <section className="studio-editor studio-editor-single dubbing-editor">
        <div className="editor-title">
          <div>
            <div className="eyebrow">{editingId ? "РЕДАКТИРОВАНИЕ СЦЕНЫ" : "НОВАЯ СЦЕНА"}</div>
            <h2>{editingId ? "Изменить сцену" : "Создать сцену"}</h2>
          </div>
          
        </div>

        <div className="dubbing-meta-fields">
          <label className="field"><span>НАЗВАНИЕ СЦЕНЫ</span>
            <input value={title} onChange={event => { setTitle(event.target.value); patchScene({ title: event.target.value }); }} maxLength={120} placeholder="Например, Погоня в городе"/>
          </label>
          <label className="field"><span>ОПИСАНИЕ</span>
            <input value={description} onChange={event => setDescription(event.target.value)} maxLength={1000} placeholder="Что предстоит озвучить?"/>
          </label>
        </div>

        {legacyNotice && <div className="dubbing-legacy-notice">{legacyNotice}</div>}

        <div className="dubbing-builder-layout">
          <section className="dubbing-preview-column">
            <div className="dubbing-section-heading"><div><span>01</span><strong>Видео сцены</strong></div></div>
            <MediaAssetPicker value={scene.video} maxFiles={1} disabled={busy} onChange={video => patchScene({ video })}/>
            {scene.video[0] && (
              <div className="dubbing-video-editor">
                <video
                  ref={videoRef}
                  src={scene.video[0].mediaUrl ?? "/api/v1/media/" + scene.video[0].mediaAssetId + "/file"}
                  controls playsInline preload="metadata"
                  onLoadedMetadata={event => setPlaybackMs(Math.round(event.currentTarget.currentTime * 1000))}
                  onTimeUpdate={event => { const currentMs = Math.round(event.currentTarget.currentTime * 1000); setPlaybackMs(currentMs); if (playbackEndMs.current !== null && currentMs >= playbackEndMs.current) { event.currentTarget.pause(); playbackEndMs.current = null; } }}
                />
                <div className="dubbing-subtitle-overlay" aria-live="polite">
                  {activeSubtitle ? <>
                    <span>{subtitleRole?.name ?? "Персонаж"}</span>
                    <strong>{activeSubtitle.text}</strong>
                  </> : null}
                </div>
                <div className="dubbing-playback-time"><Clock3 size={13}/>{(playbackMs / 1000).toFixed(2)} сек <span>/</span> {(durationMs / 1000).toFixed(2)} сек</div>
              </div>
            )}
            <div className="dubbing-audio-stems">
              <section className="dubbing-audio-stem-card">
                <div><strong>Фон, музыка и эффекты</strong><small>Отдельная дорожка без исходных голосов, целиком от нулевого таймкода и синхронно с видео. Именно она сохранится в финальном видео.</small></div>
                <MediaAssetPicker value={scene.backgroundAudio} maxFiles={1} disabled={busy} onChange={backgroundAudio => patchScene({ backgroundAudio })}/>
                <label className="dubbing-volume-control"><span>Громкость фона <b>{Math.round(scene.backgroundVolume * 100)}%</b></span><input type="range" min={0} max={1.5} step={0.05} value={scene.backgroundVolume} onChange={event => patchScene({ backgroundVolume: Number(event.target.value) })}/></label>
                {!scene.backgroundAudio.length && <small className="dubbing-audio-warning">Фоновая дорожка не добавлена: в результате останутся только новые голоса. Исходную смешанную аудиодорожку не используем, чтобы не вернуть оригинальные диалоги.</small>}
              </section>
              <section className="dubbing-audio-stem-card">
                <div><strong>Оригинальные голоса (для сверки)</strong><small>Не попадут в итоговый микс. Можно загрузить отдельно выделенную дорожку диалогов для reference.</small></div>
                <MediaAssetPicker value={scene.dialogueAudio} maxFiles={1} disabled={busy} onChange={dialogueAudio => patchScene({ dialogueAudio })}/>
                <small className="dubbing-audio-note">Автоматическое AI-разделение исходного видео пока не подключено. Экспортируй обе дорожки из аудиоредактора в WAV 48 kHz, одинаковой длины и с началом ровно в 0:00.</small>
              </section>
            </div>
            <div className="dubbing-role-editor">
              <div className="dubbing-section-heading"><div><span>02</span><strong>Персонажи</strong></div><button type="button" className="button secondary" onClick={addRole} disabled={scene.roles.length >= 32}><Plus size={14}/> Добавить</button></div>
              {scene.roles.map(role => (
                <div className="dubbing-role-row" key={role.id}>
                  <UserRound size={15}/>
                  <input value={role.name} maxLength={80} onChange={event => renameRole(role.id, event.target.value)}/>
                  <button type="button" className="studio-icon-action danger" disabled={scene.roles.length <= 1} onClick={() => removeRole(role.id)} aria-label="Удалить персонажа"><Trash2 size={14}/></button>
                </div>
              ))}
            </div>
          </section>

          <section className="dubbing-lines-column">
            <div className="dubbing-lines-toolbar">
              <div className="dubbing-section-heading"><div><span>03</span><strong>Реплики</strong></div><small>Заполнено {scene.lines.filter(line => line.text.trim()).length} из {scene.lines.length}</small></div>
              <label className="dubbing-search"><Search size={15}/><input value={search} onChange={event => setSearch(event.target.value)} placeholder="Поиск по репликам и ролям"/></label>
              <select className="dubbing-role-filter" value={roleFilter} onChange={event => setRoleFilter(event.target.value)}>
                <option value="all">Все персонажи</option>
                {scene.roles.map(role => <option key={role.id} value={role.id}>{role.name}</option>)}
              </select>
              <button type="button" className="button secondary wide" onClick={addLine} disabled={scene.lines.length >= 500}><Plus size={15}/> Добавить реплику</button>
            </div>

            <div className="dubbing-lines-scroll">
              {filteredLines.map(line => (
                <article className="dubbing-line-card" key={line.id}>
                  <header><strong>Реплика {scene.lines.findIndex(item => item.id === line.id) + 1}</strong><button type="button" className="studio-icon-action danger" disabled={scene.lines.length <= 1} onClick={() => patchScene({ lines: scene.lines.filter(item => item.id !== line.id) })}><Trash2 size={14}/></button></header>
                  <label className="field"><span>ПЕРСОНАЖ</span>
                    <select value={line.roleId} onChange={event => patchLine(line.id, { roleId: event.target.value })}>
                      {scene.roles.map(role => <option key={role.id} value={role.id}>{role.name}</option>)}
                    </select>
                  </label>
                  <label className="field"><span>ТЕКСТ РЕПЛИКИ</span>
                    <textarea rows={2} maxLength={2000} value={line.text} onChange={event => patchLine(line.id, { text: event.target.value })} placeholder="Введите реплику персонажа…"/>
                  </label>
                  <div className="dubbing-timeline-control">
                    <div className="dubbing-time-label"><span>НАЧАЛО</span><strong>{(line.startMs / 1000).toFixed(2)} с</strong></div>
                    <input type="range" min={0} max={durationMs} step={50} value={Math.min(line.startMs, durationMs)} onChange={event => patchLine(line.id, { startMs: Math.min(Number(event.target.value), line.endMs) })}/>
                    <div className="dubbing-time-inputs"><input type="number" min={0} max={durationMs} step={50} value={line.startMs} onChange={event => patchLine(line.id, { startMs: Math.min(clampTime(Number(event.target.value), durationMs), line.endMs) })}/><button type="button" onClick={() => captureTime(line.id, "startMs")} disabled={!scene.video.length}>Из видео</button></div>
                  </div>
                  <div className="dubbing-timeline-control">
                    <div className="dubbing-time-label"><span>КОНЕЦ</span><strong>{(line.endMs / 1000).toFixed(2)} с</strong></div>
                    <input type="range" min={0} max={durationMs} step={50} value={Math.min(line.endMs, durationMs)} onChange={event => patchLine(line.id, { endMs: Math.max(Number(event.target.value), line.startMs) })}/>
                    <div className="dubbing-time-inputs"><input type="number" min={line.startMs} max={durationMs} step={50} value={line.endMs} onChange={event => patchLine(line.id, { endMs: Math.max(clampTime(Number(event.target.value), durationMs), line.startMs) })}/><button type="button" onClick={() => captureTime(line.id, "endMs")} disabled={!scene.video.length}>Из видео</button></div>
                  </div>
                  <button type="button" className="dubbing-jump-button" onClick={() => jumpTo(line)}><Play size={13}/> Перейти к реплике</button>
                </article>
              ))}
              {filteredLines.length === 0 && <div className="dubbing-empty-lines">Ничего не найдено. Измени поиск или фильтр.</div>}
            </div>
          </section>
        </div>

        {error && <div className="inline-error"><X size={15}/>{error}</div>}
        <footer className="editor-footer">
          <span>{scene.roles.length} персонажей · {scene.lines.length} реплик</span>
          <div><button className="button primary" disabled={busy} onClick={() => void save()}>{busy ? "Сохраняем…" : editingId ? "Сохранить сцену" : "Создать сцену"}</button></div>
        </footer>
      </section>
    </main>
  );
}
