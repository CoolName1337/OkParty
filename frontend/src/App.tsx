import { useCallback, useEffect, useRef, useState } from "react";
import { ArrowLeft, ArrowRight, Check, ChevronDown, Copy, Crown, FileText, Gamepad2, Link2, LoaderCircle, LockKeyhole, LogIn, MonitorPlay, Plus, RefreshCw, ShieldCheck, Sparkles, Users, X } from "lucide-react";
import { HubConnectionBuilder, LogLevel } from "@microsoft/signalr";
import { QRCodeSVG } from "qrcode.react";

type Member = { memberId: string; displayName: string; role: string; isConnected: boolean; isBigScreen: boolean; teamId?: string | null };
type AliasSettings = { roundDurationSeconds: number; targetScore: number; teamMode: string; teamOneName: string; teamTwoName: string };
type Preset = { presetId: string; displayName: string; description: string; minimumPlayers: number; maximumPlayers: number; hostParticipatesAsPlayer: boolean; allowSpectators: boolean; defaultSettings?: { roundDurationSeconds: number; targetScore: number; teamMode: string }; settingsSchema?: Record<string, unknown> };
type Game = { definition: { gameId: string; displayName: string; description: string; minimumPlayers: number; maximumPlayers: number }; presets: Preset[] };
type Room = { id: string; code: string; joinUrl: string; gameId: string; presetId: string; minimumPlayers: number; maximumPlayers: number; hostParticipatesAsPlayer: boolean; allowSpectators: boolean; settings: AliasSettings; status: string; members: Member[] };
type GameState = { phase: string; round: number; currentTeam: number; currentTurnMemberId: string; scores: Record<string, number>; members: { memberId: string; displayName: string; team: number }[]; turnEndsAt: string | null; pausedRemainingSeconds?: number | null; targetScore: number; teamNames?: string[]; currentWord?: string; forbiddenWords?: string[] };
type Session = { gameId: string; version: number; state: GameState };
type Account = { userId: string; email: string; displayName: string; authenticated: boolean };
type ContentItem = { id: string; contentTypeId: string; title: string; description: string | null; visibility: string; status: string; currentVersion: number; createdAt: string; updatedAt: string };
type ContentDocument = { item: ContentItem; schemaVersion: number; payload: { words: { text: string; difficulty?: string; category?: string; forbiddenWords?: string[] }[] } };
const api = async <T,>(path: string, init?: RequestInit): Promise<T> => {
  const response = await fetch(path, { ...init, credentials: "include", headers: { "Content-Type": "application/json", ...init?.headers } });
  if (!response.ok) {
    let message = `Ошибка запроса (${response.status})`;
    try { const body = await response.json(); message = body.title ?? body.error ?? message; } catch { /* empty response */ }
    throw new Error(message);
  }
  if (response.status === 204) return undefined as T;
  return response.json() as Promise<T>;
};
const go = (path: string) => { window.history.pushState({}, "", path); window.dispatchEvent(new PopStateEvent("popstate")); };
const prettyError = (error: unknown) => error instanceof Error ? error.message : "Что-то пошло не так";

export default function App() {
  const [route, setRoute] = useState(window.location.pathname);
  const [games, setGames] = useState<Game[]>([]);
  const [guestReady, setGuestReady] = useState(false);
  const [account, setAccount] = useState<Account | null>(null);
  const [bootError, setBootError] = useState("");
  const bootstrapStarted = useRef(false);
  useEffect(() => {
    const onPop = () => setRoute(window.location.pathname);
    window.addEventListener("popstate", onPop);
    return () => window.removeEventListener("popstate", onPop);
  }, []);
  useEffect(() => {
    // React StrictMode replays effects in development. Keep guest bootstrap single-shot
    // so two initial requests cannot race to issue different guest cookies.
    if (bootstrapStarted.current) return;
    bootstrapStarted.current = true;
    api("/api/v1/guest/session", { method: "POST" })
      .then(() => api<Game[]>("/api/v1/games"))
      .then(async catalog => { setGames(catalog); const current = await api<Account>("/api/v1/account").catch(() => null); setAccount(current); setGuestReady(true); })
      .catch(error => setBootError(prettyError(error)));
  }, []);
  const navigate = (path: string) => go(path);
  const roomCode = route.match(/^\/(?:room|join)\/([A-Za-z0-9]+)/i)?.[1]?.toUpperCase();
  if (bootError) return <main className="center-screen"><div className="error-card"><ShieldCheck size={30}/><h2>Не удалось подключиться</h2><p>{bootError}</p><span>Проверь, что API и PostgreSQL с Redis запущены.</span><button className="button primary" onClick={() => location.reload()}>Повторить</button></div></main>;
  if (!guestReady) return <main className="center-screen"><LoaderCircle className="spin" size={30}/><p className="muted">Подготавливаем твоё место в OkParty…</p></main>;
  return <div className="app-shell">
    <header className="topbar"><button className="brand" onClick={() => navigate("/")}><span className="brand-mark"><Sparkles size={18}/></span>okparty<span className="brand-dot">.</span></button><div className="top-right"><button className="studio-nav" onClick={() => navigate(route === "/tv" ? "/" : "/tv")}><MonitorPlay size={14}/> {route === "/tv" ? "Обычный режим" : "Режим ТВ"}</button><button className="studio-nav" onClick={() => navigate("/studio")}><FileText size={14}/> Мои паки</button><span className="secure-label"><LockKeyhole size={13}/> {account ? account.displayName : "Гостевой режим"}</span><span className="avatar">{account ? account.displayName.slice(0,1).toUpperCase() : "G"}</span></div></header>
    {route.startsWith("/join/") && roomCode ? <JoinPage code={roomCode} onJoined={() => navigate(`/room/${roomCode}`)} onBack={() => navigate("/")}/> : roomCode ? <RoomPage code={roomCode} onBack={() => navigate("/")}/> : route === "/studio" ? <ContentStudio account={account} onBack={() => navigate("/")}/> : <HomePage games={games} account={account} onOpen={navigate} tvMode={route === "/tv"}/>}
    <footer className="footer"><span>OKPARTY © 2026</span><span>Меньше планов. Больше игры.</span></footer>
  </div>;
}

function HomePage({ games, account, onOpen, tvMode }: { games: Game[]; account: Account | null; onOpen: (path: string) => void; tvMode: boolean }) {
  const [name, setName] = useState(localStorage.getItem("okparty-name") ?? "");
  const [joinCode, setJoinCode] = useState("");
  const [selectedGame, setSelectedGame] = useState("alias");
  const [presetId, setPresetId] = useState("quick");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [mode, setMode] = useState<"create" | "join">("create");
  const [ownedPacks, setOwnedPacks] = useState<ContentItem[]>([]);
  const [selectedPackIds, setSelectedPackIds] = useState<string[]>([]);
  const [hostIsBigScreen, setHostIsBigScreen] = useState(tvMode);
  useEffect(() => { setHostIsBigScreen(tvMode); }, [tvMode]);
  const [hostParticipatesAsPlayer, setHostParticipatesAsPlayer] = useState(true);
  const [allowSpectators, setAllowSpectators] = useState(false);
  const [aliasSettings, setAliasSettings] = useState<AliasSettings>({ roundDurationSeconds: 60, targetScore: 30, teamMode: "balanced", teamOneName: "Команда 1", teamTwoName: "Команда 2" });
  const game = games.find(x => x.definition.gameId === selectedGame) ?? games[0];
  const presets = game?.presets ?? [];
  const preset = presets.find(x => x.presetId === presetId) ?? presets[0];
  useEffect(() => { if (preset && !presets.some(x => x.presetId === presetId)) setPresetId(preset.presetId); }, [game, presetId, preset, presets]);
  useEffect(() => {
    if (!preset) return;
    setHostParticipatesAsPlayer(preset.hostParticipatesAsPlayer);
    setAllowSpectators(preset.allowSpectators);
    if (preset.defaultSettings) setAliasSettings({ ...preset.defaultSettings, teamOneName: "Команда 1", teamTwoName: "Команда 2" });
  }, [preset?.presetId]);
  useEffect(() => {
    if (!account || selectedGame !== "alias") { setOwnedPacks([]); setSelectedPackIds([]); return; }
    let alive = true;
    api<ContentItem[]>("/api/v1/content").then(items => { if (alive) setOwnedPacks(items.filter(x => x.contentTypeId === "alias.words")); }).catch(() => { if (alive) setOwnedPacks([]); });
    return () => { alive = false; };
  }, [account, selectedGame]);
  useEffect(() => {
    if (!tvMode) return;
    const onRemoteKey = (event: KeyboardEvent) => {
      if (!["ArrowUp", "ArrowDown", "ArrowLeft", "ArrowRight"].includes(event.key)) return;
      const active = document.activeElement as HTMLElement | null;
      if (active && ["INPUT", "SELECT", "TEXTAREA"].includes(active.tagName)) return;
      const controls = Array.from(document.querySelectorAll<HTMLElement>(".tv-home button:not(:disabled), .tv-home input:not(:disabled), .tv-home select:not(:disabled), .tv-home a[href]"));
      if (!controls.length) return;
      const index = controls.indexOf(active as HTMLElement);
      const forward = event.key === "ArrowDown" || event.key === "ArrowRight";
      controls[(index + (forward ? 1 : -1) + controls.length) % controls.length].focus();
      event.preventDefault();
    };
    window.addEventListener("keydown", onRemoteKey);
    return () => window.removeEventListener("keydown", onRemoteKey);
  }, [tvMode]);
  const saveName = (value: string) => { setName(value); localStorage.setItem("okparty-name", value); };
  const create = async () => {
    setError("");
    if (!name.trim()) return setError("Напиши, как тебя будут видеть игроки.");
    if (!game || !preset) return setError("Пока нет доступных игр.");
    setBusy(true);
    try {
      const result = await api<{ room: Room }>("/api/v1/rooms", { method: "POST", body: JSON.stringify({ gameId: game.definition.gameId, hostDisplayName: name.trim(), presetId: preset.presetId, contentPackIds: selectedPackIds, hostIsBigScreen, hostParticipatesAsPlayer, allowSpectators, settings: selectedGame === "alias" ? aliasSettings : undefined }) });
      onOpen(`/room/${result.room.code}`);
    } catch (e) { setError(prettyError(e)); } finally { setBusy(false); }
  };
  const join = async () => {
    setError("");
    if (!name.trim()) return setError("Сначала введи своё имя.");
    if (joinCode.trim().length < 4) return setError("Проверь код комнаты.");
    setBusy(true);
    try {
      await api(`/api/v1/rooms/${joinCode.trim().toUpperCase()}/members`, { method: "POST", body: JSON.stringify({ displayName: name.trim(), asSpectator: false }) });
      localStorage.setItem("okparty-name", name.trim());
      onOpen(`/room/${joinCode.trim().toUpperCase()}`);
    } catch (e) { setError(prettyError(e)); } finally { setBusy(false); }
  };
  return <main className={tvMode ? "home tv-home" : "home"}>
    <section className="hero"><div className="hero-copy"><div className="eyebrow"><span className="eyebrow-dot"/> ТВОЯ КОМПАНИЯ. ТВОИ ПРАВИЛА.</div><h1>Вечер, который<br/><em>запомнится.</em></h1><p>Собирай друзей, создавай комнату и запускай игры. Всё начинается с одного кода.</p><div className="hero-stats"><div><strong>{games.length.toString().padStart(2, "0")}</strong><span>игр в каталоге</span></div><i/><div><strong>∞</strong><span>поводов собраться</span></div></div></div><div className="hero-art"><div className="orbit orbit-one"/><div className="orbit orbit-two"/><div className="art-card card-yellow"><span>01</span><strong>СОБЕРИ<br/>КОМАНДУ</strong><Users size={26}/></div><div className="art-card card-lilac"><span>02</span><strong>ВЫБЕРИ<br/>ИГРУ</strong><Gamepad2 size={26}/></div><div className="art-sticker">LET'S<br/>PLAY!</div><div className="art-spark">✳</div></div></section>
    <section className="action-panel"><div className="panel-heading"><div><div className="eyebrow">ПОГНАЛИ?</div><h2>Начнём с комнаты</h2></div><div className="mode-switch"><button className={mode === "create" ? "active" : ""} onClick={() => {setMode("create");setError("");}}>Создать</button><button className={mode === "join" ? "active" : ""} onClick={() => {setMode("join");setError("");}}>Присоединиться</button></div></div>
      {mode === "create" && <label className="display-mode-choice"><input type="checkbox" checked={hostIsBigScreen} onChange={e => setHostIsBigScreen(e.target.checked)}/><span><strong>Это устройство — Big Screen</strong><small>Телевизор или общий монитор. Не занимает место игрока.</small></span></label>}
      <div className="form-grid"><label className="field"><span>ТВОЁ ИМЯ</span><input value={name} onChange={e => saveName(e.target.value)} placeholder="Например, Макс" maxLength={24}/></label>
      {mode === "create" ? <><label className="field"><span>ВО ЧТО ИГРАЕМ</span><div className="select-wrap"><select value={selectedGame} onChange={e => {setSelectedGame(e.target.value);setPresetId("");}}>{games.map(g => <option key={g.definition.gameId} value={g.definition.gameId}>{g.definition.displayName}</option>)}</select><ChevronDown size={16}/></div></label><label className="field"><span>ФОРМАТ</span><div className="select-wrap"><select value={preset?.presetId ?? ""} onChange={e => setPresetId(e.target.value)}>{presets.map(p => <option key={p.presetId} value={p.presetId}>{p.displayName} · {p.minimumPlayers}–{p.maximumPlayers}</option>)}</select><ChevronDown size={16}/></div></label></> : <label className="field"><span>КОД КОМНАТЫ</span><input className="code-input" value={joinCode} onChange={e => setJoinCode(e.target.value.toUpperCase().replace(/[^A-Z0-9]/g, "").slice(0, 6))} placeholder="ABC123" maxLength={6}/></label>}</div>
      {mode === "create" && <div className="room-options">
        <label className="display-mode-choice"><input type="checkbox" checked={hostParticipatesAsPlayer} onChange={e => setHostParticipatesAsPlayer(e.target.checked)}/><span><strong>Ведущий тоже играет</strong><small>Если выключить, ведущий управляет комнатой, но не занимает место в команде.</small></span></label>
        {preset?.allowSpectators && <label className="display-mode-choice"><input type="checkbox" checked={allowSpectators} onChange={e => setAllowSpectators(e.target.checked)}/><span><strong>Разрешить зрителей</strong><small>Гости могут смотреть игру, не участвуя в командах.</small></span></label>}
      </div>}
      {mode === "create" && selectedGame === "alias" && <div className="alias-settings">
        <div className="alias-settings-heading"><strong>Правила Alias</strong><span>Настройки ведущего</span></div>
        <label className="field"><span>ВРЕМЯ НА ХОД · СЕКУНДЫ</span><select value={aliasSettings.roundDurationSeconds} onChange={e => setAliasSettings(current => ({ ...current, roundDurationSeconds: Number(e.target.value) }))}>{[30,45,60,90,120,180].map(value => <option key={value} value={value}>{value} секунд</option>)}</select></label>
        <label className="field"><span>ЦЕЛЬ · ОЧКОВ</span><input type="number" min={5} max={200} value={aliasSettings.targetScore} onChange={e => setAliasSettings(current => ({ ...current, targetScore: Number(e.target.value) }))}/></label>
        <label className="field"><span>РАСПРЕДЕЛЕНИЕ КОМАНД</span><select value={aliasSettings.teamMode} onChange={e => setAliasSettings(current => ({ ...current, teamMode: e.target.value }))}><option value="balanced">Автоматически и поровну</option><option value="manual">Распределить вручную в комнате</option></select></label>
        <div className="team-name-fields"><label className="field"><span>КОМАНДА 1</span><input maxLength={24} value={aliasSettings.teamOneName} onChange={e => setAliasSettings(current => ({ ...current, teamOneName: e.target.value }))}/></label><label className="field"><span>КОМАНДА 2</span><input maxLength={24} value={aliasSettings.teamTwoName} onChange={e => setAliasSettings(current => ({ ...current, teamTwoName: e.target.value }))}/></label></div>
        <p>При ручном режиме игроков можно будет распределить по командам в лобби перед запуском.</p>
      </div>}
      {mode === "create" && selectedGame === "alias" && <div className="pack-picker">
        <div className="pack-picker-heading"><strong>Наборы слов</strong><span>{selectedPackIds.length ? "Выбрано: " + selectedPackIds.length : "Будет стандартная колода"}</span></div>
        {!account ? <p className="muted">Войди через Google, чтобы использовать собственные приватные паки.</p> :
          ownedPacks.length ? <div className="pack-picker-list">{ownedPacks.map(pack => <label className="pack-choice" key={pack.id}>
            <input type="checkbox" checked={selectedPackIds.includes(pack.id)} onChange={e => setSelectedPackIds(current => e.target.checked ? [...current, pack.id] : current.filter(id => id !== pack.id))}/>
            <span><strong>{pack.title}</strong><small>v{pack.currentVersion} · Приватный</small></span>
          </label>)}</div> : <p className="muted">Пока нет своих паков. Создай их в разделе «Мои паки».</p>}
        <button type="button" className="text-link" onClick={() => go("/studio")}>Открыть конструктор паков <ArrowRight size={14}/></button>
      </div>}
      {error && <div className="inline-error"><X size={15}/>{error}</div>}
      <div className="panel-bottom"><span className="hint"><ShieldCheck size={15}/> Гость — без регистрации и пароля</span><button className="button primary" disabled={busy} onClick={mode === "create" ? create : join}>{busy ? <LoaderCircle className="spin" size={17}/> : mode === "create" ? <><Plus size={17}/> Создать комнату</> : <>Войти в комнату <ArrowRight size={17}/></>}</button></div>
    </section>
    <section className="game-preview"><div><div className="eyebrow">НА СТАРТЕ</div><h3>Первая игра — Alias</h3><p>Объясняй слова своей команде, не называя их. Просто, шумно, весело.</p></div><div className="preview-icon"><span>A</span><Sparkles size={22}/></div></section>
  </main>;
}


function ContentStudio({ account, onBack }: { account: Account | null; onBack: () => void }) {
  const [items, setItems] = useState<ContentItem[]>([]);
  const [title, setTitle] = useState("");
  const [description, setDescription] = useState("");
  const [wordsText, setWordsText] = useState("");
  const [editingId, setEditingId] = useState<string | null>(null);
  const [expectedVersion, setExpectedVersion] = useState(1);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const load = useCallback(async () => {
    if (!account) return;
    const result = await api<ContentItem[]>("/api/v1/content");
    setItems(result);
  }, [account]);
  useEffect(() => { void load().catch(e => setError(prettyError(e))); }, [load]);
  const reset = () => { setTitle(""); setDescription(""); setWordsText(""); setEditingId(null); setExpectedVersion(1); setError(""); };
  const edit = async (id: string) => {
    setError(""); setBusy(true);
    try {
      const document = await api<ContentDocument>(`/api/v1/content/${id}`);
      setEditingId(id); setExpectedVersion(document.item.currentVersion);
      setTitle(document.item.title); setDescription(document.item.description ?? "");
      setWordsText(document.payload.words.map(word => `${word.text}${word.forbiddenWords?.length ? " | " + word.forbiddenWords.join(", ") : ""}`).join("\n"));
    } catch (e) { setError(prettyError(e)); } finally { setBusy(false); }
  };
  const save = async () => {
    const words = wordsText.split(/\r?\n/).map(line => {
      const [text, forbidden = ""] = line.split("|", 2);
      return { text: text.trim(), forbiddenWords: forbidden.split(",").map(value => value.trim()).filter(Boolean) };
    }).filter(word => word.text);
    if (!title.trim()) { setError("Добавь название пака."); return; }
    if (!words.length) { setError("Добавь хотя бы одно слово."); return; }
    setBusy(true); setError("");
    try {
      const payload = { title: title.trim(), description: description.trim() || null, payload: { words } };
      if (editingId) {
        await api(`/api/v1/content/${editingId}`, { method: "PUT", body: JSON.stringify({ ...payload, expectedVersion }) });
      } else {
        await api("/api/v1/content", { method: "POST", body: JSON.stringify({ contentTypeId: "alias.words", ...payload }) });
      }
      reset(); await load();
    } catch (e) { setError(prettyError(e)); } finally { setBusy(false); }
  };
  return <main className="studio-wrap">
    <button className="back-link" onClick={onBack}><ArrowLeft size={16}/> На главную</button>
    <div className="studio-heading"><div><div className="eyebrow">CONTENT STUDIO</div><h1>Твои <em>паки.</em></h1><p>Создавай собственные наборы слов для Alias. По умолчанию они приватные.</p></div></div>
    {!account ? <section className="studio-login"><div className="waiting-icon"><LockKeyhole size={24}/></div><h2>Нужен аккаунт OkParty</h2><p>Играть можно гостем, но создание и хранение собственных паков доступно только зарегистрированным пользователям.</p><a className="button primary" href="/api/v1/auth/google"><LogIn size={16}/> Войти через Google</a><span className="minimum-note">Если вход не настроен, API попросит добавить Google OAuth credentials.</span></section> :
    <div className="studio-grid">
      <section className="studio-editor">
        <div className="editor-title"><div><div className="eyebrow">{editingId ? "РЕДАКТИРОВАНИЕ" : "НОВЫЙ НАБОР"}</div><h2>{editingId ? "Измени свой пак" : "Создать пак слов"}</h2></div><span className="private-pill"><LockKeyhole size={12}/> Приватный</span></div>
        <label className="field"><span>НАЗВАНИЕ</span><input value={title} onChange={e => setTitle(e.target.value)} placeholder="Например, Наши приколы" maxLength={100}/></label>
        <label className="field"><span>ОПИСАНИЕ</span><input value={description} onChange={e => setDescription(e.target.value)} placeholder="О чём этот набор?" maxLength={1000}/></label>
        <label className="field"><span>КАРТОЧКИ · ОДНА НА СТРОКУ</span><textarea className="words-editor" value={wordsText} onChange={e => setWordsText(e.target.value)} placeholder={"Банан | фрукт, жёлтый, кожура\nШрек | огр, болото\nОтпуск\nКосмос | планеты, звёзды"} /><small className="editor-hint">Формат: слово | запретное слово 1, запретное слово 2. До 8 запретных слов на карточку.</small></label>
        <div className="editor-footer"><span>{wordsText.split(/\r?\n/).filter(x => x.trim()).length} слов</span><div>{editingId && <button className="button secondary" onClick={reset}>Отмена</button>}<button className="button primary" disabled={busy} onClick={save}>{busy ? <LoaderCircle className="spin" size={16}/> : <Check size={16}/>} {editingId ? "Сохранить версию" : "Создать приватный пак"}</button></div></div>
        {error && <div className="inline-error"><X size={15}/>{error}</div>}
      </section>
      <aside className="studio-list"><div className="eyebrow">ТВОЯ КОЛЛЕКЦИЯ</div><h2>Мои паки <span>{items.length}</span></h2>{items.length ? items.map(item => <button className={editingId === item.id ? "pack-row selected" : "pack-row"} key={item.id} onClick={() => void edit(item.id)}><span className="pack-icon"><FileText size={17}/></span><span className="pack-copy"><strong>{item.title}</strong><small>{item.contentTypeId} · v{item.currentVersion}</small></span><span className="private-dot"><LockKeyhole size={13}/></span></button>) : <div className="empty-packs"><FileText size={24}/><p>Пока пусто. Создай первый пак — он появится здесь.</p></div>}</aside>
    </div>}
  </main>;
}


function JoinPage({ code, onJoined, onBack }: { code: string; onJoined: () => void; onBack: () => void }) {
  const [name, setName] = useState(localStorage.getItem("okparty-name") ?? "");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [isBigScreen, setIsBigScreen] = useState(false);
  const [asSpectator, setAsSpectator] = useState(false);
  const [allowSpectators, setAllowSpectators] = useState(false);
  useEffect(() => {
    api<Room>(`/api/v1/rooms/${code}`).then(room => setAllowSpectators(room.allowSpectators)).catch(() => undefined);
    api(`/api/v1/rooms/${code}/me`).then(() => onJoined()).catch(() => undefined);
  }, [code, onJoined]);
  const join = async () => {
    if (!name.trim()) { setError("Введи имя, чтобы друзья узнали тебя."); return; }
    setBusy(true); setError("");
    try {
      await api(`/api/v1/rooms/${code}/members`, { method: "POST", body: JSON.stringify({ displayName: name.trim(), asSpectator, isBigScreen }) });
      localStorage.setItem("okparty-name", name.trim()); onJoined();
    } catch (e) { setError(prettyError(e)); } finally { setBusy(false); }
  };
  return <main className="room-wrap join-wrap">
    <button className="back-link" onClick={onBack}><ArrowLeft size={16}/> На главную</button>
    <section className="join-card"><div className="waiting-icon"><Users size={25}/></div><div className="eyebrow">ТЕБЯ ПРИГЛАСИЛИ</div><h1>Вход в комнату <em>{code}</em></h1><p>Остался один шаг — представься компании.</p><label className="field"><span>ТВОЁ ИМЯ</span><input value={name} onChange={e => setName(e.target.value)} placeholder="Как тебя называть?" maxLength={24}/></label>{allowSpectators && <label className="display-mode-choice join-display-choice"><input type="checkbox" checked={asSpectator} onChange={e => setAsSpectator(e.target.checked)}/><span><strong>Войти зрителем</strong><small>Смотреть игру, не занимая место в команде.</small></span></label>}<label className="display-mode-choice join-display-choice"><input type="checkbox" checked={isBigScreen} onChange={e => setIsBigScreen(e.target.checked)}/><span><strong>Войти как Big Screen</strong><small>Общий экран комнаты, без участия в команде.</small></span></label>{error && <div className="inline-error"><X size={15}/>{error}</div>}<button className="button primary wide" disabled={busy} onClick={join}>{busy ? <LoaderCircle className="spin" size={17}/> : <>Войти в комнату <ArrowRight size={17}/></>}</button><span className="minimum-note"><LockKeyhole size={12}/> Гостевой вход — без регистрации</span></section>
  </main>;
}

function RoomPage({ code, onBack }: { code: string; onBack: () => void }) {
  const [room, setRoom] = useState<Room | null>(null);
  const [me, setMe] = useState<Member | null>(null);
  const [session, setSession] = useState<Session | null>(null);
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const [copied, setCopied] = useState(false);
  const [clockNow, setClockNow] = useState(Date.now());
  const [draftSettings, setDraftSettings] = useState<AliasSettings>({ roundDurationSeconds: 60, targetScore: 30, teamMode: "balanced", teamOneName: "Команда 1", teamTwoName: "Команда 2" });
  const [draftHostParticipates, setDraftHostParticipates] = useState(true);
  const [draftAllowSpectators, setDraftAllowSpectators] = useState(false);
  const refresh = useCallback(async () => {
    const result = await api<{ room: Room; member: Member }>(`/api/v1/rooms/${code}/me`);
    setRoom(result.room); setMe(result.member);
    if (result.room.status === "InGame") {
      const current = await api<Session>(`/api/v1/rooms/${code}/game`);
      setSession(current);
    }
  }, [code]);
  useEffect(() => {
    let alive = true;
    const load = async () => { try { await refresh(); if (alive) setError(""); } catch (e) { if (alive) setError(prettyError(e)); } };
    void load();
    // SignalR pushes changes immediately; keep a slow REST refresh as a resilience fallback.
    const timer = window.setInterval(() => { if (alive) void load(); }, 30000);
    return () => { alive = false; window.clearInterval(timer); };
  }, [refresh]);
  useEffect(() => {
    let disposed = false;
    const connection = new HubConnectionBuilder().withUrl("/hubs/rooms").withAutomaticReconnect().configureLogging(LogLevel.Warning).build();
    const sync = () => { if (!disposed) void refresh().catch(e => setError(prettyError(e))); };
    connection.on("RoomChanged", sync);
    connection.on("RoomGameStarted", sync);
    connection.on("GameVersionAdvanced", sync);
    connection.on("GameEvent", sync);
    connection.onreconnected(async () => {
      try { await connection.invoke("JoinRoom", code); sync(); }
      catch (e) { if (!disposed) console.warn("SignalR room rejoin failed.", e); }
    });
    connection.onclose(() => { if (!disposed) sync(); });
    void connection.start().then(() => connection.invoke("JoinRoom", code)).then(sync)
      .catch(e => { if (!disposed) console.warn("SignalR connection unavailable; REST fallback remains active.", e); });
    return () => {
      disposed = true;
      connection.off("RoomChanged", sync);
      connection.off("RoomGameStarted", sync);
      connection.off("GameVersionAdvanced", sync);
      connection.off("GameEvent", sync);
      void connection.stop();
    };
  }, [code, refresh]);
  useEffect(() => { const timer = window.setInterval(() => setClockNow(Date.now()), 250); return () => window.clearInterval(timer); }, []);
  useEffect(() => {
    if (!room) return;
    setDraftSettings({ ...room.settings, teamOneName: room.settings?.teamOneName ?? "Команда 1", teamTwoName: room.settings?.teamTwoName ?? "Команда 2" });
    setDraftHostParticipates(room.hostParticipatesAsPlayer);
    setDraftAllowSpectators(room.allowSpectators);
  }, [room?.code]);
  useEffect(() => {
    if (!me?.isBigScreen) return;
    const onRemoteKey = (event: KeyboardEvent) => {
      if (!["ArrowUp", "ArrowDown", "ArrowLeft", "ArrowRight"].includes(event.key)) return;
      const buttons = Array.from(document.querySelectorAll< HTMLButtonElement >(".big-screen-mode button:not(:disabled)"));
      if (!buttons.length) return;
      const current = document.activeElement as HTMLElement | null;
      const currentRect = current?.getBoundingClientRect();
      if (!currentRect) { buttons[0].focus(); event.preventDefault(); return; }
      const cx = currentRect.left + currentRect.width / 2, cy = currentRect.top + currentRect.height / 2;
      const candidates = buttons.map(button => { const rect = button.getBoundingClientRect(); return { button, x: rect.left + rect.width / 2, y: rect.top + rect.height / 2 }; }).filter(item => item.button !== current && (event.key === "ArrowRight" ? item.x > cx : event.key === "ArrowLeft" ? item.x < cx : event.key === "ArrowDown" ? item.y > cy : item.y < cy));
      candidates.sort((a,b) => Math.hypot(a.x-cx,a.y-cy)-Math.hypot(b.x-cx,b.y-cy));
      if (candidates[0]) { candidates[0].button.focus(); event.preventDefault(); }
    };
    window.addEventListener("keydown", onRemoteKey);
    return () => window.removeEventListener("keydown", onRemoteKey);
  }, [me?.isBigScreen]);
  const copy = async () => {
    await navigator.clipboard.writeText(`${location.origin}/join/${code}`);
    setCopied(true); window.setTimeout(() => setCopied(false), 1800);
  };
  const toggleDisplayMode = async () => {
    if (!me) return;
    setBusy(true); setError("");
    try {
      const result = await api<{ room: Room; member: Member }>(`/api/v1/rooms/${code}/me/display-mode`, { method: "POST", body: JSON.stringify({ isBigScreen: !me.isBigScreen }) });
      setRoom(result.room); setMe(result.member);
    } catch (e) { setError(prettyError(e)); } finally { setBusy(false); }
  };
  const saveLobbySettings = async () => {
    setBusy(true); setError("");
    try {
      const updated = await api<Room>(`/api/v1/rooms/${code}/settings`, { method: "PUT", body: JSON.stringify({ settings: draftSettings, hostParticipatesAsPlayer: draftHostParticipates, allowSpectators: draftAllowSpectators }) });
      setRoom(updated);
    } catch (e) { setError(prettyError(e)); } finally { setBusy(false); }
  };
  const assignTeam = async (memberId: string, teamId: string) => {
    setBusy(true); setError("");
    try { setRoom(await api<Room>(`/api/v1/rooms/${code}/members/${memberId}/team`, { method: "POST", body: JSON.stringify({ teamId: teamId || null }) })); }
    catch (e) { setError(prettyError(e)); } finally { setBusy(false); }
  };
  const changeMemberRole = async (memberId: string, role: string) => {
    setBusy(true); setError("");
    try { setRoom(await api<Room>(`/api/v1/rooms/${code}/members/${memberId}/role`, { method: "POST", body: JSON.stringify({ asSpectator: role === "Spectator" }) })); }
    catch (e) { setError(prettyError(e)); } finally { setBusy(false); }
  };
  const kickMember = async (memberId: string) => {
    if (!window.confirm("Удалить игрока из комнаты?")) return;
    setBusy(true); setError("");
    try { setRoom(await api<Room>(`/api/v1/rooms/${code}/members/${memberId}`, { method: "DELETE" })); }
    catch (e) { setError(prettyError(e)); } finally { setBusy(false); }
  };
  const start = async () => {
    setBusy(true); setError("");
    try { await api(`/api/v1/rooms/${code}/start`, { method: "POST", body: "{}" }); await refresh(); }
    catch (e) { setError(prettyError(e)); } finally { setBusy(false); }
  };
  const send = async (commandType: "alias.correct" | "alias.skip" | "alias.penalty" | "alias.host.correct" | "alias.host.skip" | "alias.host.penalty" | "alias.host.pause" | "alias.host.resume") => {
    if (!session) return;
    setBusy(true);
    try {
      await api(`/api/v1/rooms/${code}/commands`, { method: "POST", body: JSON.stringify({ commandId: crypto.randomUUID(), expectedVersion: session.version, commandType, payload: {} }) });
      await refresh();
    } catch (e) { setError(prettyError(e)); await refresh().catch(() => undefined); } finally { setBusy(false); }
  };
  if (error && !room) return <main className="room-wrap"><button className="back-link" onClick={onBack}><ArrowLeft size={16}/> На главную</button><div className="error-card"><h2>Не получилось открыть комнату</h2><p>{error}</p><span>Возможно, комната не существует или ты открыл её в другом браузере без своей гостевой cookie.</span></div></main>;
  if (!room || !me) return <main className="center-screen"><LoaderCircle className="spin" size={30}/><p className="muted">Подключаемся к комнате…</p></main>;
  const isHost = me.role === "Host";
  const active = session?.state;
  const myTurn = active?.currentTurnMemberId === me.memberId;
  const playerCount = room.members.filter(x => x.role === "Player" && !x.isBigScreen).length + (room.hostParticipatesAsPlayer && !room.members.some(x => x.role === "Host" && x.isBigScreen) ? 1 : 0);
  const secondsRemaining = active?.turnEndsAt ? Math.max(0, Math.ceil((new Date(active.turnEndsAt).getTime() - clockNow) / 1000)) : null;
  const aliasTeamNames = active?.teamNames ?? [room.settings?.teamOneName ?? "Команда 1", room.settings?.teamTwoName ?? "Команда 2"];
  const manualTeamMembers = room.members.filter(x => !x.isBigScreen && (x.role === "Player" || x.role === "Host" && room.hostParticipatesAsPlayer));
  const manualTeamsReady = room.settings?.teamMode !== "manual" || manualTeamMembers.every(x => x.teamId === "0" || x.teamId === "1") && manualTeamMembers.some(x => x.teamId === "0") && manualTeamMembers.some(x => x.teamId === "1");
  return <main className={me.isBigScreen ? "room-wrap big-screen-mode" : "room-wrap"}>
    <button className="back-link" onClick={onBack}><ArrowLeft size={16}/> На главную</button>
    <div className="room-head"><div><div className="eyebrow"><span className="eyebrow-dot"/> {room.status === "InGame" ? "ИГРА ИДЁТ" : "КОМНАТА ОЖИДАЕТ"}</div><h1>Комната <em>{code}</em></h1><p>{room.gameId.toUpperCase()} · {room.presetId} · {room.minimumPlayers}–{room.maximumPlayers} игроков</p></div><div className="room-head-actions"><button className="button secondary" disabled={room.status !== "Waiting" || busy} onClick={toggleDisplayMode}>{me.isBigScreen ? "Player view" : "Big Screen"}</button>{me.isBigScreen && <button className="button secondary" onClick={() => document.documentElement.requestFullscreen?.()}>На весь экран</button>}<button className="button secondary" onClick={copy}>{copied ? <Check size={16}/> : <Copy size={16}/>} {copied ? "Скопировано" : "Пригласить"}</button></div></div>
    <div className="room-grid"><section className="room-main">
      {active ? <div className={me.isBigScreen ? "game-board big-screen-game-board" : "game-board"}><div className="game-board-top"><span className="eyebrow">ALIAS · РАУНД {active.round}</span><span className="live-pill"><i/> LIVE</span></div><h2>{active.phase === "completed" ? (active.scores["0"] === active.scores["1"] ? "Ничья!" : `Победила ${aliasTeamNames[active.scores["0"] > active.scores["1"] ? 0 : 1]}!`) : active.phase === "paused" ? "ПАУЗА" : myTurn ? "ТВОЙ ВЫХОД!" : `Ход команды «${aliasTeamNames[active.currentTeam] ?? "?"}»`}</h2><p>{active.phase === "completed" ? `Матч завершён. Итоговый счёт: ${active.scores["0"] ?? 0} : ${active.scores["1"] ?? 0}. Сыграем ещё раз в новой комнате!` : active.phase === "paused" ? "Игра на паузе. Время остановлено, прогресс сохранён." : myTurn ? "Объясняй слово своей команде. Не называй его!" : `Сейчас ходит ${active.members.find(x => x.memberId === active.currentTurnMemberId)?.displayName ?? "игрок"}`}</p>{active.phase !== "completed" && myTurn && !me.isBigScreen && <div className="alias-current-word"><strong>{active.currentWord ?? "Подготавливаем слово…"}</strong>{!!active.forbiddenWords?.length && <small>НЕ ГОВОРИТЬ: {active.forbiddenWords.join(" · ")}</small>}</div>}<div className="score-row"><div><span>{aliasTeamNames[0]?.toUpperCase()}</span><strong>{active.scores["0"] ?? 0}</strong></div><div className="score-divider">:</div><div><span>{aliasTeamNames[1]?.toUpperCase()}</span><strong>{active.scores["1"] ?? 0}</strong></div></div><div className="team-rosters">{[0,1].map(team => <section key={team}><strong>{aliasTeamNames[team]}</strong>{active.members.filter(member => member.team === team).map(member => <span className={member.memberId === active.currentTurnMemberId ? "team-player active" : "team-player"} key={member.memberId}>{member.displayName}{member.memberId === active.currentTurnMemberId ? " · ход" : ""}</span>)}</section>)}</div>{active.phase === "playing" && (myTurn || isHost && me.isBigScreen) && <div className="game-actions"><button className="button correct" disabled={busy} onClick={() => send(myTurn ? "alias.correct" : "alias.host.correct")}><Check size={18}/> Угадали</button><button className="button skip" disabled={busy} onClick={() => send(myTurn ? "alias.skip" : "alias.host.skip")}><ArrowRight size={18}/> Пропустить</button><button className="button penalty" disabled={busy} onClick={() => send(myTurn ? "alias.penalty" : "alias.host.penalty")}><X size={18}/> Запретное слово (−1)</button></div>}{isHost && active.phase !== "completed" && <div className="alias-host-actions"><button className="button secondary" disabled={busy} onClick={() => send(active.phase === "paused" ? "alias.host.resume" : "alias.host.pause")}>{active.phase === "paused" ? "Продолжить игру" : "Пауза"}</button></div>}{me.isBigScreen && active.phase !== "completed" && <div className="big-screen-timer">{active.phase === "paused" ? active.pausedRemainingSeconds ?? "--" : secondsRemaining ?? "--"}<small>{active.phase === "paused" ? "ОСТАЛОСЬ · ПАУЗА" : "СЕКУНД"}</small></div>}<div className="turn-note">{active.phase === "paused" ? "Ход и таймер заморожены. Организатор может продолжить игру." : myTurn ? "Ты можешь отметить правильный ответ, пропуск или нарушение правила." : "Кнопки результата доступны активному игроку и организатору на общем экране."}</div></div> :
      <div className="waiting-card"><div className="waiting-icon"><Users size={25}/></div><div className="eyebrow">КОМНАТА СОЗДАНА</div><h2>Ждём остальных</h2><p>Отправь друзьям код комнаты. Как только все соберутся, можно начинать.</p><div className="room-code-big">{code}</div><div className="room-invite-qr"><QRCodeSVG value={window.location.origin + "/join/" + code} size={184} level="M" bgColor="#ffffff" fgColor="#11110f" includeMargin/><span>СКАНИРУЙ КАМЕРОЙ ТЕЛЕФОНА</span></div><button className="button secondary wide" onClick={copy}><Link2 size={16}/> Скопировать ссылку-приглашение</button>{isHost && <button className="button primary wide" disabled={busy || (playerCount) < room.minimumPlayers || !manualTeamsReady} onClick={start}>{busy ? <LoaderCircle className="spin" size={17}/> : <><Sparkles size={17}/> Запустить игру</>}</button>}<span className="minimum-note">{playerCount} / {room.minimumPlayers} игроков для старта{room.settings?.teamMode === "manual" && !manualTeamsReady ? " · распредели игроков по обеим командам" : ""}</span></div>}
      {error && <div className="inline-error"><X size={15}/>{error}</div>}
    </section><aside className="players-card"><div className="players-title"><div><div className="eyebrow">УЧАСТНИКИ</div><h3>Свои люди <span>{room.members.length}</span></h3></div><button className="icon-button" onClick={() => void refresh()}><RefreshCw size={16}/></button></div>
      {isHost && room.status === "Waiting" && <section className="lobby-settings"><div className="eyebrow">УПРАВЛЕНИЕ ЛОББИ</div><h3>Настройки матча</h3><div className="lobby-settings-grid"><label className="field"><span>ВРЕМЯ ХОДА · СЕК</span><input type="number" min={30} max={180} step={15} value={draftSettings.roundDurationSeconds} onChange={e => setDraftSettings(s => ({ ...s, roundDurationSeconds: Number(e.target.value) }))}/></label><label className="field"><span>ЦЕЛЬ · ОЧКОВ</span><input type="number" min={5} max={200} value={draftSettings.targetScore} onChange={e => setDraftSettings(s => ({ ...s, targetScore: Number(e.target.value) }))}/></label><label className="field"><span>РЕЖИМ КОМАНД</span><select value={draftSettings.teamMode} onChange={e => setDraftSettings(s => ({ ...s, teamMode: e.target.value }))}><option value="balanced">Автоматически</option><option value="manual">Вручную</option></select></label></div><div className="team-name-fields"><label className="field"><span>КОМАНДА 1</span><input maxLength={24} value={draftSettings.teamOneName} onChange={e => setDraftSettings(s => ({ ...s, teamOneName: e.target.value }))}/></label><label className="field"><span>КОМАНДА 2</span><input maxLength={24} value={draftSettings.teamTwoName} onChange={e => setDraftSettings(s => ({ ...s, teamTwoName: e.target.value }))}/></label></div><label className="display-mode-choice"><input type="checkbox" checked={draftHostParticipates} onChange={e => setDraftHostParticipates(e.target.checked)}/><span><strong>Ведущий играет</strong><small>Включить ведущего в одну из команд.</small></span></label>{room.presetId === "party" && <label className="display-mode-choice"><input type="checkbox" checked={draftAllowSpectators} onChange={e => setDraftAllowSpectators(e.target.checked)}/><span><strong>Разрешить зрителей</strong><small>Можно будет переводить участников в зрители.</small></span></label>}<button className="button secondary wide" disabled={busy} onClick={saveLobbySettings}>{busy ? <LoaderCircle className="spin" size={15}/> : <Check size={15}/>} Сохранить настройки</button><small className="lobby-help">Настройки можно менять до запуска матча. Игроков: {playerCount} / {room.maximumPlayers}.</small></section>}
      <div className="players-list">{room.members.map((member, index) => <div className="player player-managed" key={member.memberId}><div className={`player-avatar avatar-${index % 5}`}>{member.displayName.slice(0,1).toUpperCase()}</div><div className="player-name"><strong>{member.displayName} {member.memberId === me.memberId && <small>ТЫ</small>}</strong><span>{member.isBigScreen ? "Big Screen" : member.role === "Host" ? "Организатор" : member.role === "Spectator" ? "Зритель" : "Игрок"}{member.teamId != null ? ` · ${member.teamId === "0" ? (room.settings.teamOneName ?? "Команда 1") : (room.settings.teamTwoName ?? "Команда 2")}` : ""}</span></div>{member.role === "Host" && <Crown size={16} className="crown"/>}<span className={`connection-dot ${member.isConnected ? "online" : ""}`}/>
        {isHost && room.status === "Waiting" && member.role !== "Host" && <div className="member-admin"><select aria-label={`Роль игрока ${member.displayName}`} value={member.role} disabled={busy} onChange={e => void changeMemberRole(member.memberId, e.target.value)}><option value="Player">Игрок</option>{room.allowSpectators && <option value="Spectator">Зритель</option>}</select><button className="member-kick" title="Удалить из комнаты" disabled={busy} onClick={() => void kickMember(member.memberId)}><X size={14}/></button></div>}
        {isHost && room.status === "Waiting" && draftSettings.teamMode === "manual" && !member.isBigScreen && (member.role === "Player" || member.role === "Host" && room.hostParticipatesAsPlayer) && <select className="member-team-select" aria-label={`Команда игрока ${member.displayName}`} value={member.teamId ?? ""} disabled={busy} onChange={e => void assignTeam(member.memberId, e.target.value)}><option value="">Не назначена</option><option value="0">{draftSettings.teamOneName}</option><option value="1">{draftSettings.teamTwoName}</option></select>}
      </div>)}</div><div className="room-info"><div><span>Игра</span><strong>{room.gameId.toUpperCase()}</strong></div><div><span>Формат</span><strong>{room.presetId}</strong></div><div><span>Твоя роль</span><strong>{me.isBigScreen ? "Big Screen" : me.role === "Host" ? "Организатор" : me.role === "Player" ? "Игрок" : "Зритель"}</strong></div></div><div className="identity-note"><LockKeyhole size={15}/><span>Ты вернёшься в эту комнату, пока сохраняется cookie на этом устройстве.</span></div></aside></div>
  </main>;
}
