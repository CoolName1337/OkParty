import { useCallback, useEffect, useRef, useState } from "react";
import { ArrowLeft, ArrowRight, Check, ChevronDown, Copy, Crown, FileText, Gamepad2, Link2, LoaderCircle, LockKeyhole, LogIn, Plus, RefreshCw, ShieldCheck, Sparkles, Users, X } from "lucide-react";
import { HubConnectionBuilder, LogLevel } from "@microsoft/signalr";
import AliasGameRenderer from "./AliasGameRenderer";
import type { Account, ContentDocument, ContentItem, Game, GameState, Member, Preset, Room, Session, AliasSettings } from "./ui-models";
import { QRCodeSVG } from "qrcode.react";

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
  const [profileMenuOpen, setProfileMenuOpen] = useState(false);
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
  const catalogGameId = route.match(/^\/catalog\/([A-Za-z0-9_-]+)/i)?.[1];
  if (bootError) return <main className="center-screen"><div className="error-card"><ShieldCheck size={30}/><h2>Не удалось подключиться</h2><p>{bootError}</p><span>Проверь, что API и PostgreSQL с Redis запущены.</span><button className="button primary" onClick={() => location.reload()}>Повторить</button></div></main>;
  if (!guestReady) return <main className="center-screen"><LoaderCircle className="spin" size={30}/><p className="muted">Подготавливаем твоё место в OkParty…</p></main>;
  return <div className="app-shell">
    <header className="topbar"><button className="brand" onClick={() => navigate("/")}><span className="brand-mark"><Sparkles size={18}/></span>okparty<span className="brand-dot">.</span></button><div className="top-right"><div className={profileMenuOpen ? "profile-menu open" : "profile-menu"} onMouseEnter={() => setProfileMenuOpen(true)} onMouseLeave={() => setProfileMenuOpen(false)}><button className="profile-trigger" onClick={() => setProfileMenuOpen(value => !value)}><span className="avatar">{account ? account.displayName.slice(0,1).toUpperCase() : "G"}</span><span className="profile-trigger-copy"><strong>{account ? account.displayName : "Гость"}</strong><small>{account ? "Аккаунт OkParty" : "Гостевой режим"}</small></span><ChevronDown size={14}/></button><div className="profile-dropdown"><button onClick={() => { navigate("/settings"); setProfileMenuOpen(false); }} disabled><ShieldCheck size={15}/> Настройки <small>Скоро</small></button><button onClick={() => { navigate("/studio"); setProfileMenuOpen(false); }}><FileText size={15}/> Studio</button><button disabled><Sparkles size={15}/> Billing <small>Скоро</small></button>{!account && <a href="/api/v1/auth/google"><LogIn size={15}/> Войти через Google</a>}</div></div></div></header>
    {route.startsWith("/join/") && roomCode ? <JoinPage code={roomCode} onJoined={() => navigate(`/room/${roomCode}`)} onBack={() => navigate("/")}/> : roomCode ? <RoomPage code={roomCode} games={games} onBack={() => navigate("/")}/> : route === "/studio" ? <ContentStudio account={account} onBack={() => navigate("/")}/> : catalogGameId ? <CatalogPage gameId={catalogGameId} games={games} account={account} onOpen={navigate}/> : <HomePage games={games} account={account} onOpen={navigate} tvMode={route === "/tv"}/>}
    <footer className="footer"><span>OKPARTY © 2026</span><span>Меньше планов. Больше игры.</span></footer>
  </div>;
}

function HomePage({ games, account, onOpen, tvMode }: { games: Game[]; account: Account | null; onOpen: (path: string) => void; tvMode: boolean }) {
  const [name, setName] = useState(localStorage.getItem("okparty-name") ?? "");
  const [joinCode, setJoinCode] = useState("");
  const [selectedGame, setSelectedGame] = useState(games[0]?.definition.gameId ?? "alias");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [mode, setMode] = useState<"create" | "join">("create");
  const [ownedPacks, setOwnedPacks] = useState<ContentItem[]>([]);
  const [packSearch, setPackSearch] = useState("");
  const [selectedPackIds, setSelectedPackIds] = useState<string[]>([]);
  const [packFilter, setPackFilter] = useState<"all" | "alias">("all");
  const [hostIsBigScreen, setHostIsBigScreen] = useState(tvMode);
  const [aliasSettings] = useState<AliasSettings>({ roundDurationSeconds: 60, targetScore: 30, teamMode: "balanced", teamOneName: "Команда 1", teamTwoName: "Команда 2" });

  useEffect(() => { setHostIsBigScreen(tvMode); }, [tvMode]);
  useEffect(() => {
    if (!account) { setOwnedPacks([]); return; }
    let alive = true;
    api<ContentItem[]>("/api/v1/content").then(items => { if (alive) setOwnedPacks(items); })
      .catch(() => { if (alive) setOwnedPacks([]); });
    return () => { alive = false; };
  }, [account]);

  useEffect(() => {
    if (!tvMode) return;
    const onRemoteKey = (event: KeyboardEvent) => {
      if (!["ArrowUp", "ArrowDown", "ArrowLeft", "ArrowRight"].includes(event.key)) return;
      const active = document.activeElement as HTMLElement | null;
      if (active && ["INPUT", "SELECT", "TEXTAREA"].includes(active.tagName)) return;
      const controls = Array.from(document.querySelectorAll<HTMLElement>(".tv-home button:not(:disabled), .tv-home input:not(:disabled), .tv-home a[href]"));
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
  const create = async (targetGame?: Game, contentPackIds: string[] = selectedPackIds) => {
    const game = targetGame ?? games.find(item => item.definition.gameId === selectedGame) ?? games[0];
    const preset = game?.presets[0];
    setError("");
    if (!name.trim()) { setMode("create"); setSelectedGame(game?.definition.gameId ?? selectedGame); setError("Сначала укажи имя — оно появится в комнате."); return; }
    if (!game || !preset) { setError("Для этого режима пока нет доступной конфигурации запуска."); return; }
    setBusy(true);
    try {
      const result = await api<{ room: Room }>("/api/v1/rooms", {
        method: "POST",
        body: JSON.stringify({
          gameId: game.definition.gameId,
          hostDisplayName: name.trim(),
          presetId: preset.presetId,
          contentPackIds,
          hostIsBigScreen,
          hostParticipatesAsPlayer: preset.hostParticipatesAsPlayer,
          allowSpectators: preset.allowSpectators,
          settings: game.definition.gameId === "alias" ? aliasSettings : preset.defaultSettings
        })
      });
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

  const filteredPacks = ownedPacks.filter(pack => {
    const matchesSearch = pack.title.toLowerCase().includes(packSearch.toLowerCase())
      || (pack.description ?? "").toLowerCase().includes(packSearch.toLowerCase());
    const matchesType = packFilter === "all" || pack.contentTypeId === "alias.words";
    return matchesSearch && matchesType;
  });
  const aliasGame = games.find(item => item.definition.gameId === "alias");

  return <main className={tvMode ? "home-layout tv-home-layout tv-home" : "home-layout"}>
    <aside className="catalog-sidebar">
      <div className="catalog-sidebar-heading">КАТАЛОГ</div>
      <button className="catalog-link active" onClick={() => document.getElementById("popular-modes")?.scrollIntoView({ behavior: "smooth" })}><Gamepad2 size={17}/> Все режимы</button>
      <div className="catalog-group-label">ИГРЫ</div>
      {games.map(game => <button key={game.definition.gameId} className={selectedGame === game.definition.gameId ? "catalog-link selected" : "catalog-link"} onClick={() => onOpen(`/catalog/${game.definition.gameId}`)}><Gamepad2 size={16}/>{game.definition.displayName}</button>)}
      <button className="catalog-link catalog-soon" disabled><Users size={16}/> WhoAmI <small>скоро</small></button>
      <button className="catalog-link catalog-soon" disabled><FileText size={16}/> Квизы <small>скоро</small></button>
      <div className="catalog-divider"/>
      <button className="catalog-link catalog-soon" disabled><Plus size={16}/> Своя игра <small>скоро</small></button>

    </aside>

    <div className="home-main">
      <section className="hero home-hero">
        <div className="hero-copy">
          <div className="eyebrow"><span className="eyebrow-dot"/> ТВОЯ КОМПАНИЯ. ТВОИ ПРАВИЛА.</div>
          <h1>Вечер, который<br/><em>запомнится.</em></h1>
          <p>Создай комнату, позови друзей и выбери, во что играть. Одна комната — сколько угодно вечеров.</p>
          <div className="hero-stats"><div><strong>{games.length.toString().padStart(2, "0")}</strong><span>режимов доступно</span></div><i/><div><strong>∞</strong><span>поводов собраться</span></div></div>
        </div>
        <div className="hero-art"><div className="orbit orbit-one"/><div className="orbit orbit-two"/><div className="art-card card-yellow"><span>01</span><strong>СОБЕРИ<br/>КОМАНДУ</strong><Users size={26}/></div><div className="art-card card-lilac"><span>02</span><strong>ВЫБЕРИ<br/>ИГРУ</strong><Gamepad2 size={26}/></div><div className="art-sticker">LET'S<br/>PLAY!</div><div className="art-spark">✳</div></div>
      </section>

      <section className="action-panel home-room-panel">
        <div className="panel-heading"><div><div className="eyebrow">ТВОЯ КОМНАТА</div><h2>{mode === "create" ? "Создать или подключиться" : "Войти по коду"}</h2></div><div className="mode-switch"><button className={mode === "create" ? "active" : ""} onClick={() => { setMode("create"); setError(""); }}>Создать</button><button className={mode === "join" ? "active" : ""} onClick={() => { setMode("join"); setError(""); }}>Подключиться</button></div></div>
        <div className="home-room-fields">
          <label className="field"><span>ТВОЁ ИМЯ</span><input value={name} onChange={e => saveName(e.target.value)} placeholder="Как тебя называть?" maxLength={24}/></label>
          {mode === "join" && <label className="field"><span>КОД КОМНАТЫ</span><input className="code-input" value={joinCode} onChange={e => setJoinCode(e.target.value.toUpperCase().replace(/[^A-Z0-9]/g, "").slice(0, 6))} placeholder="ABC123" maxLength={6}/></label>}
        </div>
        {mode === "create" && <label className="display-mode-choice home-display-choice"><input type="checkbox" checked={hostIsBigScreen} onChange={e => setHostIsBigScreen(e.target.checked)}/><span><strong>Это устройство — Big Screen</strong><small>Телевизор или общий монитор. Не занимает место игрока.</small></span></label>}
        {error && <div className="inline-error"><X size={15}/>{error}</div>}
        <div className="panel-bottom"><span className="hint"><ShieldCheck size={15}/> Гостевой вход — без регистрации</span><button className="button primary" disabled={busy} onClick={() => mode === "create" ? void create() : void join()}>{busy ? <LoaderCircle className="spin" size={17}/> : mode === "create" ? <><Plus size={17}/> Создать комнату</> : <>Войти в комнату <ArrowRight size={17}/></>}</button></div>
      </section>

      <section className="popular-section" id="popular-modes">
        <div className="section-heading"><div><div className="eyebrow">ВЫБИРАЙ ИГРУ</div><h2>Популярные режимы</h2></div><span>{games.length} доступно</span></div>
        <div className="popular-grid">
          {games.map((game, index) => <button className="popular-card" key={game.definition.gameId} onClick={() => { setSelectedGame(game.definition.gameId); setSelectedPackIds([]); void create(game, []); }}>
            <span className={index % 2 === 0 ? "popular-card-art art-lime" : "popular-card-art art-lilac"}><Gamepad2 size={28}/><small>{String(index + 1).padStart(2, "0")}</small></span>
            <span className="popular-card-copy"><strong>{game.definition.displayName}</strong><small>{game.definition.description || "Играй вместе с друзьями"}</small><em>{game.presets[0]?.minimumPlayers ?? game.definition.minimumPlayers}–{game.presets[0]?.maximumPlayers ?? game.definition.maximumPlayers} игроков</em></span>
            <span className="popular-card-arrow"><ArrowRight size={18}/></span>
          </button>)}
        </div>
      </section>

   </div>
  </main>;
}



function CatalogPage({ gameId, games, account, onOpen }: { gameId: string; games: Game[]; account: Account | null; onOpen: (path: string) => void }) {
  const game = games.find(item => item.definition.gameId === gameId);
  const [packs, setPacks] = useState<ContentItem[]>([]);
  const [query, setQuery] = useState("");
  const [category, setCategory] = useState("all");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [name, setName] = useState(localStorage.getItem("okparty-name") ?? "");
  useEffect(() => { let alive=true; if(account) api<ContentItem[]>("/api/v1/content").then(items=>{if(alive)setPacks(items);}).catch(()=>undefined); return()=>{alive=false;}; },[account]);
  const compatible = packs.filter(pack => game?.definition.supportedContentTypeIds?.includes(pack.contentTypeId));
  const categories = Array.from(new Set(compatible.map(pack=>pack.contentTypeId)));
  const filtered = compatible.filter(pack => (category==="all" || pack.contentTypeId===category) && (pack.title+" "+(pack.description??"")).toLowerCase().includes(query.toLowerCase()));
  const create = async (contentPackIds: string[] = []) => {
    const preset=game?.presets[0];
    if(!game || !preset) return setError("Для этого режима пока нет доступного формата запуска.");
    if(!name.trim()) return setError("Укажи имя игрока перед созданием комнаты.");
    setBusy(true);setError("");
    try {
      const result=await api<{room:Room}>("/api/v1/rooms",{method:"POST",body:JSON.stringify({gameId:game.definition.gameId,hostDisplayName:name.trim(),presetId:preset.presetId,contentPackIds,hostIsBigScreen:false,hostParticipatesAsPlayer:preset.hostParticipatesAsPlayer,allowSpectators:preset.allowSpectators,settings:game.definition.gameId==="alias"?{roundDurationSeconds:60,targetScore:30,teamMode:"balanced",teamOneName:"Команда 1",teamTwoName:"Команда 2"}:preset.defaultSettings})});
      localStorage.setItem("okparty-name",name.trim());onOpen("/room/"+result.room.code);
    } catch(e){setError(prettyError(e));} finally{setBusy(false);}
  };
  if(!game) return <main className="catalog-page"><button className="back-link" onClick={()=>onOpen("/")}>← На главную</button><p>Режим не найден.</p></main>;
  return <main className="catalog-page">
    <button className="back-link" onClick={()=>onOpen("/")}><ArrowLeft size={16}/> На главную</button>
    <section className="catalog-hero"><div className="eyebrow">КАТАЛОГ · РЕЖИМ</div><h1>{game.definition.displayName}</h1><p>{game.definition.description}</p><label className="field"><span>ИМЯ ДЛЯ КОМНАТЫ</span><input value={name} onChange={e=>setName(e.target.value)} placeholder="Как тебя называть?" maxLength={24}/></label><button className="button primary" disabled={busy} onClick={()=>void create()}>{busy?<LoaderCircle className="spin" size={16}/>:<Plus size={16}/>} Быстрый старт без пака</button></section>
    <section className="catalog-results"><div className="section-heading"><div><div className="eyebrow">ВЫБЕРИ КОНТЕНТ</div><h2>Паки для {game.definition.displayName}</h2></div><span>{filtered.length} найдено</span></div>
      <div className="catalog-toolbar"><label className="pack-search"><LockKeyhole size={16}/><input value={query} onChange={e=>setQuery(e.target.value)} placeholder="Поиск по названию и описанию..."/></label><select value={category} onChange={e=>setCategory(e.target.value)}><option value="all">Все категории</option>{categories.map(value=><option key={value} value={value}>{value}</option>)}</select></div>
      {!account ? <div className="catalog-empty"><LockKeyhole size={20}/><p>Войди в аккаунт, чтобы просматривать личные паки. Каталог публичных паков появится здесь отдельно.</p></div> : filtered.length ? <div className="catalog-pack-grid">{filtered.map((pack,index)=><button className="catalog-pack-card" key={pack.id} disabled={busy} onClick={()=>void create([pack.id])}><div className={index%2?"catalog-pack-art lilac":"catalog-pack-art"}><FileText size={28}/></div><div className="catalog-pack-copy"><strong>{pack.title}</strong><p>{pack.description || "Пользовательский набор контента"}</p><small>{pack.contentTypeId} · v{pack.currentVersion}</small></div><ArrowRight size={18}/></button>)}</div> : <div className="catalog-empty"><FileText size={20}/><p>{query?"Ничего не найдено.":"Подходящих паков пока нет. Можно запустить режим без пака."}</p></div>}
      {error && <div className="inline-error"><X size={15}/>{error}</div>}
    </section>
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

function RoomPage({ code, games, onBack }: { code: string; games: Game[]; onBack: () => void }) {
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
  const [draftGameId, setDraftGameId] = useState("");
  const [draftPresetId, setDraftPresetId] = useState("");
  const [draftContentPackIds, setDraftContentPackIds] = useState<string[]>([]);
  const [availablePacks, setAvailablePacks] = useState<ContentItem[]>([]);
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
  useEffect(() => { void api<ContentItem[]>("/api/v1/content").then(setAvailablePacks).catch(() => setAvailablePacks([])); }, []);
  useEffect(() => {
    if (!room) return;
    setDraftSettings({ ...room.settings, teamOneName: room.settings?.teamOneName ?? "Команда 1", teamTwoName: room.settings?.teamTwoName ?? "Команда 2" });
    setDraftHostParticipates(room.hostParticipatesAsPlayer);
    setDraftAllowSpectators(room.allowSpectators);
    setDraftGameId(room.gameId);
    setDraftPresetId(room.presetId ?? "");
    setDraftContentPackIds(room.contentPacks?.map(pack => pack.contentId) ?? []);
  }, [room?.code, room?.gameId, room?.presetId]);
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
  const selectedActivity = games.find(game => game.definition.gameId === draftGameId);
  const selectedActivityPreset = selectedActivity?.presets.find(preset => preset.presetId === draftPresetId) ?? selectedActivity?.presets[0];
  const compatiblePacks = availablePacks.filter(pack => selectedActivity?.definition.supportedContentTypeIds?.includes(pack.contentTypeId));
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
  const saveActivity = async () => {
    if (!selectedActivity || !selectedActivityPreset) { setError("Выбери доступный режим и формат."); return; }
    setBusy(true); setError("");
    try {
      const settings = draftGameId === "alias" && room?.gameId === "alias"
        ? draftSettings
        : selectedActivityPreset.defaultSettings ?? {};
      const updated = await api<Room>(`/api/v1/rooms/${code}/activity`, {
        method: "PUT",
        body: JSON.stringify({
          gameId: draftGameId,
          presetId: selectedActivityPreset.presetId,
          contentPackIds: draftContentPackIds,
          hostParticipatesAsPlayer: draftHostParticipates,
          allowSpectators: draftAllowSpectators,
          settings
        })
      });
      setRoom(updated);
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
  const copyRoomCode = async () => {
    await navigator.clipboard.writeText(code);
    setCopied(true); window.setTimeout(() => setCopied(false), 1800);
  };

  const manualTeamMembers = room.members.filter(x => !x.isBigScreen && (x.role === "Player" || x.role === "Host" && room.hostParticipatesAsPlayer));
  const manualTeamsReady = room.settings?.teamMode !== "manual" || manualTeamMembers.every(x => x.teamId === "0" || x.teamId === "1") && manualTeamMembers.some(x => x.teamId === "0") && manualTeamMembers.some(x => x.teamId === "1");
  if (room.status === "Waiting") return <main className={me.isBigScreen ? "room-wrap big-screen-mode" : "room-wrap"}>
    <div className="room-head room-head-compact">
      <div><div className="eyebrow"><span className="eyebrow-dot"/> КОМНАТА ОЖИДАЕТ</div><h1>Лобби</h1><p>{playerCount} игроков · {room.minimumPlayers} нужно для старта</p></div>
      <div className="room-head-actions">{me.isBigScreen && <button className="button secondary" onClick={() => document.documentElement.requestFullscreen?.()}>На весь экран</button>}<button className="button secondary" onClick={toggleDisplayMode} disabled={busy}>{me.isBigScreen ? "Режим игрока" : "Big Screen"}</button></div>
    </div>
    <div className="room-lobby-layout">
      <section className="room-lobby-panel room-lobby-general">
        <div className="eyebrow">ПРИГЛАШЕНИЕ</div>
        <button className="room-lobby-code" onClick={copyRoomCode} title="Скопировать код комнаты">{code}<small>{copied ? "СКОПИРОВАНО" : "НАЖМИ, ЧТОБЫ СКОПИРОВАТЬ КОД"}</small></button>
        {isHost && <section className="lobby-settings">
          <div className="eyebrow">НАСТРОЙКИ КОМНАТЫ</div>
          <label className="display-mode-choice"><input type="checkbox" checked={draftHostParticipates} disabled={busy} onChange={e => setDraftHostParticipates(e.target.checked)}/><span><strong>Хост участвует в игре</strong><small>Включать ведущего в число игроков, если это поддерживает режим.</small></span></label>
          <label className="display-mode-choice"><input type="checkbox" checked={draftAllowSpectators} disabled={busy} onChange={e => setDraftAllowSpectators(e.target.checked)}/><span><strong>Разрешить зрителей</strong><small>Зрители могут подключиться, не занимая игровое место.</small></span></label>
          <button className="button secondary wide" disabled={busy} onClick={saveLobbySettings}>{busy ? <LoaderCircle className="spin" size={15}/> : <Check size={15}/>} Сохранить настройки</button>
        </section>}
        <div className="room-info"><div><span>Твоя роль</span><strong>{me.isBigScreen ? "Big Screen" : isHost ? "Организатор" : me.role === "Player" ? "Игрок" : "Зритель"}</strong></div><div><span>Статус</span><strong>Ожидание</strong></div></div>
      </section>

      <section className="room-lobby-panel room-lobby-players">
        <div className="players-title"><div><div className="eyebrow">УЧАСТНИКИ</div><h3>Игроки <span>{room.members.length}</span></h3></div><button className="icon-button" onClick={() => void refresh()} title="Обновить"><RefreshCw size={16}/></button></div>
        <div className="players-list">{room.members.map((member,index) => <div className="player player-managed" key={member.memberId}>
          <div className={`player-avatar avatar-${index % 5}`}>{member.displayName.slice(0,1).toUpperCase()}</div>
          <div className="player-name"><strong>{member.displayName} {member.memberId === me.memberId && <small>ТЫ</small>}</strong><span>{member.isBigScreen ? "Big Screen" : member.role === "Host" ? "Организатор" : member.role === "Spectator" ? "Зритель" : "Игрок"}{member.teamId != null ? ` · ${member.teamId}` : ""}</span></div>
          {member.role === "Host" && <Crown size={16} className="crown"/>}<span className={`connection-dot ${member.isConnected ? "online" : ""}`}/>
          {isHost && member.memberId !== me.memberId && <div className="member-admin"><select aria-label={`Роль игрока ${member.displayName}`} value={member.role} disabled={busy} onChange={e => void changeMemberRole(member.memberId,e.target.value)}><option value="Player">Игрок</option>{room.allowSpectators && <option value="Spectator">Зритель</option>}</select><button className="member-kick" title="Удалить игрока" disabled={busy} onClick={() => void kickMember(member.memberId)}><X size={14}/></button></div>}
          {isHost && room.gameId === "alias" && draftSettings.teamMode === "manual" && !member.isBigScreen && member.role === "Player" && <select className="member-team-select" value={member.teamId ?? ""} disabled={busy} onChange={e => void assignTeam(member.memberId,e.target.value)}><option value="">Без команды</option><option value="0">{draftSettings.teamOneName}</option><option value="1">{draftSettings.teamTwoName}</option></select>}
        </div>)}</div>
        <div className="identity-note"><LockKeyhole size={15}/><span>Участники сохраняются при смене режима в этой комнате.</span></div>
      </section>

      <section className="room-lobby-panel room-lobby-activity">
        <div className="eyebrow">ВЫБРАННЫЙ РЕЖИМ</div>
        <div className="activity-cover"><Gamepad2 size={42}/></div>
        <h2>{selectedActivity?.definition.displayName ?? room.gameId}</h2>
        <p>{selectedActivity?.definition.description ?? "Игровой режим OkParty"}</p>
        {isHost && <div className="activity-editor">
          <label className="field"><span>РЕЖИМ</span><select value={draftGameId} disabled={busy} onChange={e => {const next=games.find(game => game.definition.gameId===e.target.value);setDraftGameId(e.target.value);setDraftPresetId(next?.presets[0]?.presetId ?? "");setDraftContentPackIds([]);if(next?.presets[0]){setDraftHostParticipates(next.presets[0].hostParticipatesAsPlayer);setDraftAllowSpectators(next.presets[0].allowSpectators);}}}>{games.map(game=><option key={game.definition.gameId} value={game.definition.gameId}>{game.definition.displayName}</option>)}</select></label>
          <label className="field"><span>ФОРМАТ</span><select value={selectedActivityPreset?.presetId ?? ""} disabled={busy || !selectedActivity} onChange={e => {const next=selectedActivity?.presets.find(preset=>preset.presetId===e.target.value);setDraftPresetId(e.target.value);if(next){setDraftHostParticipates(next.hostParticipatesAsPlayer);setDraftAllowSpectators(next.allowSpectators);}}}>{selectedActivity?.presets.map(preset=><option key={preset.presetId} value={preset.presetId}>{preset.displayName}</option>)}</select></label>
          {compatiblePacks.length>0 && <div className="activity-pack-options"><span>ПАКИ</span>{compatiblePacks.map(pack=><label key={pack.id}><input type="checkbox" checked={draftContentPackIds.includes(pack.id)} onChange={e=>setDraftContentPackIds(current=>e.target.checked?[...current,pack.id]:current.filter(id=>id!==pack.id))}/>{pack.title}</label>)}</div>}
          {room.gameId === "alias" && <><h3>Правила Alias</h3><div className="lobby-settings-grid"><label className="field"><span>ВРЕМЯ ХОДА · СЕК</span><input type="number" min={30} max={180} step={15} value={draftSettings.roundDurationSeconds} onChange={e=>setDraftSettings(v=>({...v,roundDurationSeconds:Number(e.target.value)}))}/></label><label className="field"><span>ЦЕЛЬ · ОЧКОВ</span><input type="number" min={5} max={200} value={draftSettings.targetScore} onChange={e=>setDraftSettings(v=>({...v,targetScore:Number(e.target.value)}))}/></label><label className="field"><span>КОМАНДЫ</span><select value={draftSettings.teamMode} onChange={e=>setDraftSettings(v=>({...v,teamMode:e.target.value}))}><option value="balanced">Автоматически</option><option value="manual">Вручную</option></select></label></div><div className="team-name-fields"><label className="field"><span>КОМАНДА 1</span><input value={draftSettings.teamOneName} onChange={e=>setDraftSettings(v=>({...v,teamOneName:e.target.value}))}/></label><label className="field"><span>КОМАНДА 2</span><input value={draftSettings.teamTwoName} onChange={e=>setDraftSettings(v=>({...v,teamTwoName:e.target.value}))}/></label></div></>}
          <button className="button primary wide" disabled={busy || !selectedActivityPreset} onClick={() => void saveActivity()}>{busy ? <LoaderCircle className="spin" size={15}/> : <Check size={15}/>} Применить режим</button>
        </div>}
        <button className="room-lobby-qr" onClick={copy} title="Скопировать ссылку подключения"><QRCodeSVG value={window.location.origin + "/join/" + code} size={150} level="M" bgColor="#ffffff" fgColor="#11110f" includeMargin/><span>{copied ? "ССЫЛКА СКОПИРОВАНА" : "НАЖМИ, ЧТОБЫ СКОПИРОВАТЬ ССЫЛКУ"}</span></button>
      </section>

      <div className="room-lobby-launch">{isHost && <button className="button primary" disabled={busy || playerCount < room.minimumPlayers || !manualTeamsReady} onClick={start}>{busy ? <LoaderCircle className="spin" size={17}/> : <><Sparkles size={17}/> Запустить игру</>}</button>}<span className="minimum-note">{playerCount} / {room.minimumPlayers} игроков для старта{!manualTeamsReady ? " · распредели игроков по обеим командам" : ""}</span></div>
    </div>
    {error && <div className="inline-error"><X size={15}/>{error}</div>}
  </main>;

  return <main className={me.isBigScreen ? "room-wrap big-screen-mode" : "room-wrap"}>
    <button className="back-link" onClick={onBack}><ArrowLeft size={16}/> На главную</button>
    <div className="room-head"><div><div className="eyebrow"><span className="eyebrow-dot"/> {room.status === "InGame" ? "ИГРА ИДЁТ" : "КОМНАТА ОЖИДАЕТ"}</div><h1>Комната <em>{code}</em></h1><p>{room.gameId.toUpperCase()} · {room.presetId} · {room.minimumPlayers}–{room.maximumPlayers} игроков</p></div><div className="room-head-actions"><button className="button secondary" disabled={room.status !== "Waiting" || busy} onClick={toggleDisplayMode}>{me.isBigScreen ? "Player view" : "Big Screen"}</button>{me.isBigScreen && <button className="button secondary" onClick={() => document.documentElement.requestFullscreen?.()}>На весь экран</button>}<button className="button secondary" onClick={copy}>{copied ? <Check size={16}/> : <Copy size={16}/>} {copied ? "Скопировано" : "Пригласить"}</button></div></div>
    <div className="room-grid"><section className="room-main">
      {<AliasGameRenderer active={active} me={me} isHost={isHost} myTurn={myTurn} busy={busy} secondsRemaining={secondsRemaining} aliasTeamNames={aliasTeamNames} send={send}/>  : active ? <div className="waiting-card"><div className="waiting-icon"><Gamepad2 size={25}/></div><div className="eyebrow">АКТИВНОСТЬ ЗАПУЩЕНА</div><h2>{selectedActivity?.definition.displayName ?? room.gameId}</h2><p>Для этой активности ещё не подключён экранный интерфейс в клиенте. Игровая сессия и комната остаются доступны.</p></div> : <div className="waiting-card"><div className="waiting-icon"><Users size={25}/></div><div className="eyebrow">КОМНАТА СОЗДАНА</div><h2>Ждём остальных</h2><p>Отправь друзьям код комнаты. Как только все соберутся, можно начинать.</p><div className="room-code-big">{code}</div><div className="room-invite-qr"><QRCodeSVG value={window.location.origin + "/join/" + code} size={184} level="M" bgColor="#ffffff" fgColor="#11110f" includeMargin/><span>СКАНИРУЙ КАМЕРОЙ ТЕЛЕФОНА</span></div><button className="button secondary wide" onClick={copy}><Link2 size={16}/> Скопировать ссылку-приглашение</button>{isHost && <button className="button primary wide" disabled={busy || (playerCount) < room.minimumPlayers || !manualTeamsReady} onClick={start}>{busy ? <LoaderCircle className="spin" size={17}/> : <><Sparkles size={17}/> Запустить игру</>}</button>}<span className="minimum-note">{playerCount} / {room.minimumPlayers} игроков для старта{room.settings?.teamMode === "manual" && !manualTeamsReady ? " · распредели игроков по обеим командам" : ""}</span></div>}
      {error && <div className="inline-error"><X size={15}/>{error}</div>}
    </section><aside className="players-card"><div className="players-title"><div><div className="eyebrow">УЧАСТНИКИ</div><h3>Свои люди <span>{room.members.length}</span></h3></div><button className="icon-button" onClick={() => void refresh()}><RefreshCw size={16}/></button></div>
      {isHost && room.status === "Waiting" && <section className="lobby-settings"><div className="eyebrow">УПРАВЛЕНИЕ ЛОББИ</div><h3>Настройки комнаты</h3>
        <div className="activity-editor">
          <label className="field"><span>АКТИВНОСТЬ</span><select value={draftGameId} disabled={busy} onChange={e => { const next = games.find(game => game.definition.gameId === e.target.value); setDraftGameId(e.target.value); setDraftPresetId(next?.presets[0]?.presetId ?? ""); setDraftContentPackIds([]); if (next?.presets[0]) { setDraftHostParticipates(next.presets[0].hostParticipatesAsPlayer); setDraftAllowSpectators(next.presets[0].allowSpectators); } }}>{
            games.map(game => <option key={game.definition.gameId} value={game.definition.gameId}>{game.definition.displayName}</option>)
          }</select></label>
          <label className="field"><span>ФОРМАТ</span><select value={selectedActivityPreset?.presetId ?? ""} disabled={busy || !selectedActivity} onChange={e => { const next = selectedActivity?.presets.find(preset => preset.presetId === e.target.value); setDraftPresetId(e.target.value); if (next) { setDraftHostParticipates(next.hostParticipatesAsPlayer); setDraftAllowSpectators(next.allowSpectators); } }}>{
            selectedActivity?.presets.map(preset => <option key={preset.presetId} value={preset.presetId}>{preset.displayName} · {preset.minimumPlayers}–{preset.maximumPlayers}</option>)
          }</select></label>
          {compatiblePacks.length > 0 && <div className="activity-pack-options"><span>ПАКИ КОНТЕНТА</span>{compatiblePacks.map(pack => <label key={pack.id}><input type="checkbox" checked={draftContentPackIds.includes(pack.id)} onChange={e => setDraftContentPackIds(current => e.target.checked ? [...current, pack.id] : current.filter(id => id !== pack.id))}/>{pack.title}</label>)}</div>}
          {selectedActivity?.definition.supportedContentTypeIds?.length && !compatiblePacks.length && <small className="lobby-help">Нет доступных паков этого типа в аккаунте владельца.</small>}
          <button className="button secondary wide" disabled={busy || !selectedActivityPreset} onClick={() => void saveActivity()}>{busy ? <LoaderCircle className="spin" size={15}/> : <Check size={15}/>} Применить активность</button>
        </div>
        {room.gameId === "alias" && <><h3>Правила Alias</h3><div className="lobby-settings-grid"><label className="field"><span>ВРЕМЯ ХОДА · СЕК</span><input type="number" min={30} max={180} step={15} value={draftSettings.roundDurationSeconds} onChange={e => setDraftSettings(s => ({ ...s, roundDurationSeconds: Number(e.target.value) }))}/></label><label className="field"><span>ЦЕЛЬ · ОЧКОВ</span><input type="number" min={5} max={200} value={draftSettings.targetScore} onChange={e => setDraftSettings(s => ({ ...s, targetScore: Number(e.target.value) }))}/></label><label className="field"><span>РЕЖИМ КОМАНД</span><select value={draftSettings.teamMode} onChange={e => setDraftSettings(s => ({ ...s, teamMode: e.target.value }))}><option value="balanced">Автоматически</option><option value="manual">Вручную</option></select></label></div><div className="team-name-fields"><label className="field"><span>КОМАНДА 1</span><input maxLength={24} value={draftSettings.teamOneName} onChange={e => setDraftSettings(s => ({ ...s, teamOneName: e.target.value }))}/></label><label className="field"><span>КОМАНДА 2</span><input maxLength={24} value={draftSettings.teamTwoName} onChange={e => setDraftSettings(s => ({ ...s, teamTwoName: e.target.value }))}/></label></div><label className="display-mode-choice"><input type="checkbox" checked={draftHostParticipates} onChange={e => setDraftHostParticipates(e.target.checked)}/><span><strong>Ведущий играет</strong><small>Включить ведущего в одну из команд.</small></span></label>{room.presetId === "party" && <label className="display-mode-choice"><input type="checkbox" checked={draftAllowSpectators} onChange={e => setDraftAllowSpectators(e.target.checked)}/><span><strong>Разрешить зрителей</strong><small>Можно будет переводить участников в зрители.</small></span></label>}<button className="button secondary wide" disabled={busy} onClick={saveLobbySettings}>{busy ? <LoaderCircle className="spin" size={15}/> : <Check size={15}/>} Сохранить настройки</button><small className="lobby-help">Настройки можно менять до запуска матча. Игроков: {playerCount} / {room.maximumPlayers}.</small></>}</section>}
      <div className="players-list">{room.members.map((member, index) => <div className="player player-managed" key={member.memberId}><div className={`player-avatar avatar-${index % 5}`}>{member.displayName.slice(0,1).toUpperCase()}</div><div className="player-name"><strong>{member.displayName} {member.memberId === me.memberId && <small>ТЫ</small>}</strong><span>{member.isBigScreen ? "Big Screen" : member.role === "Host" ? "Организатор" : member.role === "Spectator" ? "Зритель" : "Игрок"}{member.teamId != null ? ` · ${member.teamId === "0" ? (room.settings.teamOneName ?? "Команда 1") : (room.settings.teamTwoName ?? "Команда 2")}` : ""}</span></div>{member.role === "Host" && <Crown size={16} className="crown"/>}<span className={`connection-dot ${member.isConnected ? "online" : ""}`}/>
        {isHost && room.status === "Waiting" && member.role !== "Host" && <div className="member-admin"><select aria-label={`Роль игрока ${member.displayName}`} value={member.role} disabled={busy} onChange={e => void changeMemberRole(member.memberId, e.target.value)}><option value="Player">Игрок</option>{room.allowSpectators && <option value="Spectator">Зритель</option>}</select><button className="member-kick" title="Удалить из комнаты" disabled={busy} onClick={() => void kickMember(member.memberId)}><X size={14}/></button></div>}
        {isHost && room.status === "Waiting" && room.gameId === "alias" && draftSettings.teamMode === "manual" && !member.isBigScreen && (member.role === "Player" || member.role === "Host" && room.hostParticipatesAsPlayer) && <select className="member-team-select" aria-label={`Команда игрока ${member.displayName}`} value={member.teamId ?? ""} disabled={busy} onChange={e => void assignTeam(member.memberId, e.target.value)}><option value="">Не назначена</option><option value="0">{draftSettings.teamOneName}</option><option value="1">{draftSettings.teamTwoName}</option></select>}
      </div>)}</div><div className="room-info"><div><span>Игра</span><strong>{room.gameId.toUpperCase()}</strong></div><div><span>Формат</span><strong>{room.presetId}</strong></div><div><span>Твоя роль</span><strong>{me.isBigScreen ? "Big Screen" : me.role === "Host" ? "Организатор" : me.role === "Player" ? "Игрок" : "Зритель"}</strong></div></div><div className="identity-note"><LockKeyhole size={15}/><span>Ты вернёшься в эту комнату, пока сохраняется cookie на этом устройстве.</span></div></aside></div>
  </main>;
}
