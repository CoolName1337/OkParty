import type { ChangeEvent, CSSProperties } from "react";
import { useCallback, useEffect, useRef, useState } from "react";
import { ArrowLeft, ArrowRight, Check, ChevronDown, Copy, Crown, FileText, Gamepad2, Link2, LoaderCircle, LockKeyhole, LogIn, MonitorPlay, Plus, Search, ShieldCheck, SlidersHorizontal, Sparkles, Users, Flag, X, Brain, Clapperboard, Trash2, Pencil, Play, Lock, Unlock, Filter, Layers } from "lucide-react";
import { HubConnectionBuilder, LogLevel } from "@microsoft/signalr";
import AliasGameRenderer from "./AliasGameRenderer";
import QuizGameRenderer, { type QuizState } from "./QuizGameRenderer";
import QuizContentStudio from "./QuizContentStudio";
import WhoAmIGameRenderer from "./WhoAmIGameRenderer";
import WhoAmIContentStudio from "./WhoAmIContentStudio";
import JeopardyContentStudio from "./JeopardyContentStudio";
import JeopardyGameRenderer, { type JeopardyState } from "./JeopardyGameRenderer";
import DubbingGameRenderer from "./DubbingGameRenderer";
import DubbingContentStudio from "./DubbingContentStudio";
import { MediaLibraryProvider } from "./MediaLibraryContext";
import BillingPage from "./BillingPage";
import type { Account, ContentDocument, ContentItem, Game, Member, Room, Session, AliasSettings } from "./ui-models";
import { QRCodeSVG } from "qrcode.react";

const createCommandId = (): string => {
  // randomUUID() is only exposed in secure contexts (HTTPS/localhost).
  // getRandomValues() also works on ordinary HTTP LAN origins in modern browsers.
  const bytes = new Uint8Array(16);
  if (globalThis.crypto?.getRandomValues) globalThis.crypto.getRandomValues(bytes);
  else for (let index = 0; index < bytes.length; index++) bytes[index] = Math.floor(Math.random() * 256);
  bytes[6] = (bytes[6] & 0x0f) | 0x40;
  bytes[8] = (bytes[8] & 0x3f) | 0x80;
  const hex = Array.from(bytes, value => value.toString(16).padStart(2, "0")).join("");
  return hex.slice(0, 8) + "-" + hex.slice(8, 12) + "-" + hex.slice(12, 16) + "-" + hex.slice(16, 20) + "-" + hex.slice(20);
};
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
const prettyError = (error: unknown) => {
  const message = error instanceof Error ? error.message : "Что-то пошло не так";
  const dubbingErrors: Record<string, string> = {
    "dubbing.roles_not_assigned": "Назначь исполнителя каждому персонажу с репликами.",
    "dubbing.role_not_assigned": "Эта реплика не относится к выбранным тобой персонажам.",
    "dubbing.not_your_turn": "Сейчас очередь другого участника.",
    "dubbing.line_not_active": "Ведущий ещё не открыл эту реплику.",
    "dubbing.recording.not_your_turn": "Сейчас очередь другого участника.",
    "dubbing.recording.size_invalid": "Запись слишком большая. Максимум — 10 МБ.",
    "dubbing.recording.room_quota_exceeded": "В комнате закончилась квота на записи.",
    "dubbing.recording.attempts_exceeded": "Ты исчерпал лимит загрузок записей для этой комнаты.",
    "dubbing.recording.participant_quota_exceeded": "Ты исчерпал лимит объёма записей для этой комнаты.",
    "dubbing.render_output_too_large": "Итоговое видео превышает лимит 500 МБ.",
    "dubbing.retakes_exceeded": "Для этой реплики закончились переозвучки.",
    "dubbing.background_audio_missing": "Не найдена загруженная фоновая дорожка.",
    "dubbing.scene_pack_required": "Для запуска выбери одну сцену дубляжа."
  };
  return dubbingErrors[message] ?? message;
};

// Android TV remotes are exposed inconsistently by TV browsers: some send
// KeyboardEvent.key, others only the Android keyCode/which value.
const getRemoteDirection = (event: KeyboardEvent): "up" | "down" | "left" | "right" | null => {
  const key = event.key;
  if (key === "ArrowUp" || event.keyCode === 19 || event.which === 19) return "up";
  if (key === "ArrowDown" || event.keyCode === 20 || event.which === 20) return "down";
  if (key === "ArrowLeft" || event.keyCode === 21 || event.which === 21) return "left";
  if (key === "ArrowRight" || event.keyCode === 22 || event.which === 22) return "right";
  return null;
};
const isRemoteConfirm = (event: KeyboardEvent) =>
  (event.key !== "Enter" && event.key !== " ") &&
  (event.keyCode === 23 || event.which === 23);

const moveTvFocus = (selector: string, direction: "up" | "down" | "left" | "right") => {
  const controls = Array.from(document.querySelectorAll<HTMLElement>(selector))
    .filter(element => element.getClientRects().length > 0
      && getComputedStyle(element).visibility !== "hidden"
      && !element.hasAttribute("disabled")
      && element.getAttribute("aria-hidden") !== "true");
  if (!controls.length) return false;
  const current = document.activeElement as HTMLElement | null;
  if (!current || current === document.body || !controls.includes(current)) {
    const first = controls[0];
    first.focus();
    first.scrollIntoView({ block: "nearest", inline: "nearest" });
    return true;
  }
  const rect = current.getBoundingClientRect();
  const cx = rect.left + rect.width / 2;
  const cy = rect.top + rect.height / 2;
  const candidates = controls.map(element => {
    const target = element.getBoundingClientRect();
    const dx = target.left + target.width / 2 - cx;
    const dy = target.top + target.height / 2 - cy;
    const primary = direction === "right" ? dx : direction === "left" ? -dx : direction === "down" ? dy : -dy;
    const cross = direction === "left" || direction === "right" ? Math.abs(dy) : Math.abs(dx);
    return { element, primary, score: primary + cross * 1.65 };
  }).filter(item => item.element !== current && item.primary > 2);
  candidates.sort((a, b) => a.score - b.score);
  const next = candidates[0]?.element;
  if (!next) return false;
  next.focus();
  next.scrollIntoView({ block: "nearest", inline: "nearest" });
  return true;
};

export default function App() {
  const [route, setRoute] = useState(window.location.pathname);
  const [games, setGames] = useState<Game[]>([]);
  const [guestReady, setGuestReady] = useState(false);
  const [account, setAccount] = useState<Account | null>(null);
  const [bootError, setBootError] = useState("");
  const [profileMenuOpen, setProfileMenuOpen] = useState(false);
  const [loginOpen, setLoginOpen] = useState(false);
  const [adUpgradeOpen, setAdUpgradeOpen] = useState(false);
  const [locale, setLocale] = useState<"ru" | "en">(() => { const saved = localStorage.getItem("okparty-locale"); if (saved === "ru" || saved === "en") return saved; return navigator.language.toLowerCase().startsWith("ru") ? "ru" : "en"; });
  useEffect(() => { localStorage.setItem("okparty-locale", locale); document.documentElement.lang = locale; document.title = locale === "ru" ? "OkParty — вечер начинается здесь" : "OkParty — game night starts here"; document.querySelector('meta[name="description"]')?.setAttribute("content", locale === "ru" ? "OkParty — игры для компаний и друзей." : "OkParty — party games for friends and groups."); window.dispatchEvent(new Event("okparty-locale-change")); }, [locale]);
  // Ad placements can dispatch this event to offer the ad-free plan without coupling
  // the advertising SDK to billing UI. No ad placement is enabled yet.
  useEffect(() => {
    const onAdVisible = () => setAdUpgradeOpen(true);
    window.addEventListener("okparty:ad-visible", onAdVisible);
    return () => window.removeEventListener("okparty:ad-visible", onAdVisible);
  }, []);
  const bootstrapStarted = useRef(false);
  useEffect(() => {
    const onPop = () => setRoute(window.location.pathname);
    window.addEventListener("popstate", onPop);
    return () => window.removeEventListener("popstate", onPop);
  }, []);
  // Remote navigation is an input method, not a display mode. Activate it
  // lazily when D-pad keys arrive, regardless of route or BigScreen state.
  useEffect(() => {
    const selector = "button:not(:disabled), a[href], input:not(:disabled), select:not(:disabled), textarea:not(:disabled), [role='button']:not([aria-disabled='true']), [tabindex]:not([tabindex='-1'])";
    const onRemoteKey = (event: KeyboardEvent) => {
      const direction = getRemoteDirection(event);
      const confirm = isRemoteConfirm(event);
      if (!direction && !confirm) return;
      document.body.classList.add("tv-remote-active");
      const active = document.activeElement as HTMLElement | null;
      if (confirm) {
        if (!active || active === document.body) {
          moveTvFocus(selector, "down");
          event.preventDefault();
          return;
        }
        if (active.matches("button, a[href], select, input, [role='button']")) {
          active.click();
          event.preventDefault();
        }
        return;
      }
      if (!direction) return;
      // Some TV browsers report Android key codes but do not translate them
      // into native select navigation. Keep the focused select usable.
      if (active instanceof HTMLSelectElement) {
        const step = direction === "up" || direction === "left" ? -1 : 1;
        const next = Math.max(0, Math.min(active.options.length - 1, active.selectedIndex + step));
        if (next !== active.selectedIndex) {
          active.selectedIndex = next;
          active.dispatchEvent(new Event("change", { bubbles: true }));
        }
        event.preventDefault();
        return;
      }
      if (active && (active.tagName === "INPUT" || active.tagName === "TEXTAREA" || active.isContentEditable)) return;
      if (moveTvFocus(selector, direction)) event.preventDefault();
    };
    window.addEventListener("keydown", onRemoteKey, true);
    return () => {
      window.removeEventListener("keydown", onRemoteKey, true);
      document.body.classList.remove("tv-remote-active");
    };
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
  const catalogRoute = route === "/catalog" || route.startsWith("/catalog/");
  const catalogGameId = route.match(/^\/catalog\/([A-Za-z0-9_-]+)/i)?.[1] ?? (route === "/catalog" ? new URLSearchParams(window.location.search).get("mode") : null);
  if (bootError) return <main className="center-screen"><div className="error-card"><ShieldCheck size={30}/><h2>Не удалось подключиться</h2><p>{bootError}</p><span>Проверь, что API и PostgreSQL с Redis запущены.</span><button className="button primary" onClick={() => location.reload()}>Повторить</button></div></main>;
  if (!guestReady) return <main className="center-screen"><LoaderCircle className="spin" size={30}/><p className="muted">Подготавливаем твоё место в OkParty…</p></main>;
  return <div className="app-shell">
    <header className="topbar"><button className="brand" onClick={() => navigate("/")}><span className="brand-mark"><Sparkles size={18}/></span>okparty<span className="brand-dot">.</span></button><div className="top-right"><div className={profileMenuOpen ? "profile-menu open" : "profile-menu"} onMouseEnter={() => setProfileMenuOpen(true)} onMouseLeave={() => setProfileMenuOpen(false)} onFocus={() => setProfileMenuOpen(true)}><button className="profile-trigger" onClick={() => setProfileMenuOpen(value => !value)}><span className="avatar">{account ? account.displayName.slice(0,1).toUpperCase() : "G"}</span><span className="profile-trigger-copy"><strong>{account ? account.displayName : "Гость"}</strong><small>{account ? "Аккаунт OkParty" : "Гостевой режим"}</small></span><ChevronDown size={14}/></button><div className="profile-dropdown"><button onClick={() => { navigate("/settings"); setProfileMenuOpen(false); }}><ShieldCheck size={15}/> {locale === "ru" ? "Настройки" : "Settings"}</button><button onClick={() => { navigate("/studio"); setProfileMenuOpen(false); }}><FileText size={15}/> Studio</button><button onClick={() => { navigate("/billing"); setProfileMenuOpen(false); }}><Sparkles size={15}/> Billing</button>{!account && <button onClick={() => { setLoginOpen(true); setProfileMenuOpen(false); }}><LogIn size={15}/> {locale === "ru" ? "Войти" : "Sign in"}</button>}</div></div></div></header>
    {route === "/billing" ? <BillingPage locale={locale} account={account} onBack={() => navigate("/")}/> : route === "/settings" ? <SettingsPage locale={locale} onLocaleChange={setLocale} onBack={() => navigate("/")}/> : route.startsWith("/join/") && roomCode ? <JoinPage code={roomCode} onJoined={() => navigate(`/room/${roomCode}`)} onBack={() => navigate("/")}/> : roomCode ? <RoomPage code={roomCode} games={games} account={account} locale={locale} onBack={() => navigate("/")}/> : route === "/studio" ? <ContentStudio account={account} games={games} locale={locale} onOpen={navigate} onBack={() => navigate("/")}/> : catalogRoute ? <CatalogPage gameId={catalogGameId} games={games} account={account} onOpen={navigate}/> : <HomePage games={games} onOpen={navigate} tvMode={route === "/tv"}/>}
    {loginOpen && <div className="auth-modal-backdrop" role="presentation" onMouseDown={event => { if (event.target === event.currentTarget) setLoginOpen(false); }}><section className="auth-modal" role="dialog" aria-modal="true" aria-labelledby="auth-title"><button className="auth-modal-close" onClick={() => setLoginOpen(false)} aria-label="Close"><X size={18}/></button><div className="brand-mark"><Sparkles size={18}/></div><h2 id="auth-title">{locale === "ru" ? "Войти в OkParty" : "Sign in to OkParty"}</h2><p>{locale === "ru" ? "Сохраняй свои паки и настройки между устройствами." : "Keep your packs and settings synced across devices."}</p><a className="button primary wide" href="/api/v1/auth/google"><LogIn size={17}/> Google</a><small>{locale === "ru" ? "Другие способы входа появятся позже." : "More sign-in options are coming soon."}</small></section></div>}
    {adUpgradeOpen && <div className="upgrade-modal-backdrop" role="presentation" onMouseDown={event => { if (event.target === event.currentTarget) setAdUpgradeOpen(false); }}><section className="upgrade-modal" role="dialog" aria-modal="true" aria-labelledby="ad-upgrade-title"><button className="upgrade-modal-close" onClick={() => setAdUpgradeOpen(false)} aria-label="Close"><X size={18}/></button><div className="billing-icon"><Crown size={22}/></div><h2 id="ad-upgrade-title">{locale === "ru" ? "Не хочешь смотреть рекламу?" : "Rather play without ads?"}</h2><p>{locale === "ru" ? "Перейди на Plus или Pro — в этих планах реклама отключена." : "Upgrade to Plus or Pro to remove ads."}</p><div className="upgrade-modal-actions"><button className="button secondary" onClick={() => setAdUpgradeOpen(false)}>{locale === "ru" ? "Продолжить" : "Continue"}</button><button className="button primary" onClick={() => { setAdUpgradeOpen(false); navigate("/billing"); }}>{locale === "ru" ? "Сменить план" : "View plans"}</button></div></section></div>}<footer className="footer"><span>OKPARTY © 2026</span><span>Меньше планов. Больше игры.</span></footer>
  </div>;
}

function packVisibilityLabel(value?: string) {
  return value === "public" ? "Публичный" : value === "unlisted" ? "По ссылке" : value === "private" ? "Приватный" : (value || "Пак");
}

function PackInfo({ pack, gameName }: { pack: ContentItem; gameName?: string }) {
  const updated = pack.updatedAt ? new Date(pack.updatedAt) : null;
  const updatedLabel = updated && !Number.isNaN(updated.getTime()) ? updated.toLocaleDateString("ru-RU", { day: "numeric", month: "long", year: "numeric" }) : "";
  return <div className="pack-info">
    <div className="pack-info-art">{pack.previewImage ? <img src={pack.previewImage} alt="" loading="lazy"/> : <FileText size={34}/>}</div>
    <div className="pack-info-copy">
      <span className="pack-info-eyebrow">ПАК{gameName ? " · " + gameName.toUpperCase() : ""}</span>
      <h3>{pack.title}</h3>
      <p>{pack.description || "Пользовательский набор контента"}</p>
      <div className="pack-info-chips"><span>{pack.contentTypeId}</span><span>версия {pack.currentVersion}</span><span>{packVisibilityLabel(pack.visibility)}</span>{updatedLabel && <span>обновлён {updatedLabel}</span>}</div>
    </div>
  </div>;
}

function HomePage({ games, onOpen, tvMode }: { games: Game[]; onOpen: (path: string) => void; tvMode: boolean }) {
  const [name, setName] = useState(localStorage.getItem("okparty-name") ?? "");
  const [joinCode, setJoinCode] = useState("");
  const selectedGame = games[0]?.definition.gameId ?? "alias";
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [mode, setMode] = useState<"create" | "join">("create");

  const [aliasSettings] = useState<AliasSettings>({ roundDurationSeconds: 60, targetScore: 30, teamCount: 2, teamOneName: "Команда 1", teamTwoName: "Команда 2", teamThreeName: "Команда 3", teamFourName: "Команда 4", teamFiveName: "Команда 5", teamSixName: "Команда 6", teamSevenName: "Команда 7", teamEightName: "Команда 8", skipPenalty: false, completeLastWordAfterTimeout: true });


  const saveName = (value: string) => { setName(value); localStorage.setItem("okparty-name", value); };
  const create = async (targetGame?: Game, contentPackIds: string[] = []) => {
    const game = targetGame ?? games.find(item => item.definition.gameId === selectedGame) ?? games[0];
    
    setError("");
    if (!name.trim()) { setMode("create"); setError("Сначала укажи имя — оно появится в комнате."); return; }
    if (!game) { setError("Для этого режима пока нет доступной конфигурации запуска."); return; }
    if (game.definition.gameId === "jeopardy" && contentPackIds.length === 0) { setMode("create"); setError("Для «Своей игры» сначала выбери или создай табло в Studio."); return; }
    setBusy(true);
    try {
      const result = await api<{ room: Room }>("/api/v1/rooms", {
        method: "POST",
        body: JSON.stringify({
          gameId: game.definition.gameId,
          hostDisplayName: name.trim(),
          
          contentPackIds,
          hostIsBigScreen: false,
          hostParticipatesAsPlayer: Boolean(game.definition.capabilities & 8),
          
          settings: game.definition.gameId === "alias" ? aliasSettings : game.defaultSettings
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
      await api(`/api/v1/rooms/${joinCode.trim().toUpperCase()}/members`, { method: "POST", body: JSON.stringify({ displayName: name.trim(), }) });
      localStorage.setItem("okparty-name", name.trim());
      onOpen(`/room/${joinCode.trim().toUpperCase()}`);
    } catch (e) { setError(prettyError(e)); } finally { setBusy(false); }
  };

  return <main className={tvMode ? "home-layout tv-home-layout tv-home" : "home-layout"}>
    <aside className="catalog-sidebar">
      <div className="catalog-sidebar-heading">КАТАЛОГ</div>
      <button className="catalog-link" onClick={() => onOpen("/catalog")}><Gamepad2 size={17}/> Все режимы</button>
      <div className="catalog-group-label">ИГРЫ</div>
      {games.map(game => <button key={game.definition.gameId} className="catalog-link" onClick={() => onOpen(`/catalog?mode=${encodeURIComponent(game.definition.gameId)}`)}><Gamepad2 size={16}/>{game.definition.displayName}</button>)}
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
        {error && <div className="inline-error"><X size={15}/>{error}</div>}
        <div className="panel-bottom"><span className="hint"><ShieldCheck size={15}/> Гостевой вход — без регистрации</span><button className="button primary" disabled={busy} onClick={() => mode === "create" ? void create() : void join()}>{busy ? <LoaderCircle className="spin" size={17}/> : mode === "create" ? <><Plus size={17}/> Создать комнату</> : <>Войти в комнату <ArrowRight size={17}/></>}</button></div>
      </section>

      <section className="popular-section" id="popular-modes">
        <div className="section-heading"><div><div className="eyebrow">ВЫБИРАЙ ИГРУ</div><h2>Популярные режимы</h2></div><span>{games.length} доступно</span></div>
        <div className="popular-grid">
          {games.map((game, index) => <button className="popular-card" key={game.definition.gameId} onClick={() => onOpen(`/catalog/${game.definition.gameId}`)}>
            <span className={index % 2 === 0 ? "popular-card-art art-lime" : "popular-card-art art-lilac"}><Gamepad2 size={28}/><small>{String(index + 1).padStart(2, "0")}</small></span>
            <span className="popular-card-copy"><strong>{game.definition.displayName}</strong><small>{game.definition.description || "Играй вместе с друзьями"}</small><em>{game.definition.minimumPlayers}–{game.definition.maximumPlayers} игроков</em></span>
            <span className="popular-card-arrow"><ArrowRight size={18}/></span>
          </button>)}
        </div>
      </section>

   </div>
  </main>;
}



function CatalogPage({ gameId, games, account, onOpen }: { gameId: string | null; games: Game[]; account: Account | null; onOpen: (path: string) => void }) {
  const [packs, setPacks] = useState<ContentItem[]>([]);
  const [query, setQuery] = useState("");
  const [category, setCategory] = useState("all");
  const [sort, setSort] = useState<"popular" | "name" | "newest">("popular");
  const [gameFilter, setGameFilter] = useState(gameId ?? "all");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [name, setName] = useState(localStorage.getItem("okparty-name") ?? "");
  const [sheet, setSheet] = useState<"hidden" | "peek" | "full">("hidden");
  const [preview, setPreview] = useState<ContentItem | null>(null);
  const [previewGame, setPreviewGame] = useState<Game | null>(null);
  const nameRef = useRef<HTMLInputElement>(null);

  useEffect(() => { setGameFilter(gameId ?? "all"); }, [gameId]);
  useEffect(() => {
    if (sheet === "hidden" || sheet === "full") return;
    const onKey = (event: KeyboardEvent) => { if (event.key === "Escape") setSheet("hidden"); };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [sheet]);
  useEffect(() => {
    let alive = true;
    const load = async () => {
      try {
        const publicItems = await api<ContentItem[]>("/api/v1/content/discover?limit=50");
        const ownItems = account ? await api<ContentItem[]>("/api/v1/content") : [];
        const byId = new Map<string, ContentItem>();
        for (const item of publicItems) byId.set(item.id, item);
        for (const item of ownItems) byId.set(item.id, item);
        if (alive) setPacks(Array.from(byId.values()));
      } catch { if (alive) setPacks([]); }
    };
    void load();
    return () => { alive = false; };
  }, [account]);

  const selectedGame = games.find(game => game.definition.gameId === gameFilter) ?? null;
  const selectGameFilter = (value: string) => {
    setGameFilter(value);
    setCategory("all");
    setError("");
    onOpen(value === "all" ? "/catalog" : "/catalog?mode=" + encodeURIComponent(value));
  };
  const compatible = packs.map(pack => ({ pack, game: games.find(game => game.definition.supportedContentTypeIds?.includes(pack.contentTypeId)) }))
    .filter(item => item.game && (gameFilter === "all" || item.game.definition.gameId === gameFilter));
  const categories = Array.from(new Set([...compatible.map(item => item.pack.contentTypeId), ...games.filter(game => gameFilter === "all" || game.definition.gameId === gameFilter).flatMap(game => game.definition.supportedContentTypeIds ?? [])]));
  const categoryLabels: Record<string, string> = { "jeopardy.board": "Своя игра", "quiz.questions": "Квиз", "alias.words": "Alias", "whoami.identities": "WhoAmI" };
  const categoryLabel = (value: string) => categoryLabels[value] ?? value;
  const normalizedQuery = query.trim().toLowerCase();
  const filtered = compatible.filter(({ pack }) =>
    (category === "all" || pack.contentTypeId === category) &&
    (pack.title + " " + (pack.description ?? "")).toLowerCase().includes(normalizedQuery));
  const sorted = [...filtered].sort((a, b) => sort === "name"
    ? a.pack.title.localeCompare(b.pack.title)
    : sort === "newest" ? b.pack.updatedAt.localeCompare(a.pack.updatedAt) : 0);

  const create = async (targetGame: Game | null = selectedGame, contentPackIds: string[] = []) => {
    if (!targetGame) { setError("Сначала выбери игровой режим."); return; }
    
    
    if (!name.trim()) { setError("Укажи имя игрока перед созданием комнаты."); nameRef.current?.focus(); return; }
    setBusy(true);
    setError("");
    try {
      const result = await api<{ room: Room }>("/api/v1/rooms", {
        method: "POST",
        body: JSON.stringify({
          gameId: targetGame.definition.gameId,
          hostDisplayName: name.trim(),
          
          contentPackIds,
          hostIsBigScreen: false,
          hostParticipatesAsPlayer: Boolean(targetGame.definition.capabilities & 8),
          settings: targetGame.definition.gameId === "alias"
            ? { roundDurationSeconds: 60, targetScore: 30, teamOneName: "Команда 1", teamTwoName: "Команда 2", completeLastWordAfterTimeout: true }
            : targetGame.defaultSettings
        })
      });
      localStorage.setItem("okparty-name", name.trim());
      onOpen("/room/" + result.room.code);
    } catch (cause) {
      setError(prettyError(cause));
      setSheet(current => current === "full" ? "peek" : current);
    } finally { setBusy(false); }
  };

  const pickPack = (pack: ContentItem, targetGame: Game) => {
    if (busy) return;
    if (sheet === "peek" && preview?.id === pack.id) {
      setSheet("full");
      void create(targetGame, [pack.id]);
      return;
    }
    setPreview(pack);
    setPreviewGame(targetGame);
    setError("");
    setSheet("peek");
  };

  return <>
    <main className={"catalog-page" + (sheet !== "hidden" ? " has-sheet" : "")}>
      <button className="back-link" onClick={() => onOpen("/")}><ArrowLeft size={16}/> На главную</button>
      <section className="catalog-hero">
        <div className="eyebrow">OKPARTY · КАТАЛОГ</div>
        <h1>Во что сыграем?</h1>
        <p>Выбери режим, найди подходящий пак или запусти игру без него. Комната создастся после выбора.</p>
        <label className="field"><span>ИМЯ ДЛЯ КОМНАТЫ</span><input ref={nameRef} value={name} onChange={event => setName(event.target.value)} placeholder="Как тебя называть?" maxLength={24}/></label>
      </section>
      <section className="catalog-results">
        <div className="section-heading"><div><div className="eyebrow">ВЫБЕРИ РЕЖИМ</div><h2>Паки и наборы</h2></div><span>{sorted.length} найдено</span></div>
        <div className="room-catalog-mode-chips catalog-page-mode-chips">
          <button type="button" className={gameFilter === "all" ? "active" : ""} onClick={() => selectGameFilter("all")}><Layers size={15}/> Все режимы</button>
          {games.map(game => <button type="button" key={game.definition.gameId} className={gameFilter === game.definition.gameId ? "active" : ""} onClick={() => selectGameFilter(game.definition.gameId)}>
            {game.definition.gameId === "quiz" ? <Brain size={15}/> : game.definition.gameId === "alias" ? <Clapperboard size={15}/> : game.definition.gameId === "whoami" ? <Users size={15}/> : <Gamepad2 size={15}/>}
            <span>{game.definition.displayName}</span>
          </button>)}
        </div>
        <div className="catalog-toolbar">
          <label className="pack-search"><Search size={16}/><input value={query} onChange={event => setQuery(event.target.value)} placeholder="Поиск по названию и описанию..."/></label>
          <select value={category} onChange={event => setCategory(event.target.value)}><option value="all">Все категории</option>{categories.map(value => <option key={value} value={value}>{categoryLabel(value)}</option>)}</select>
          <button type="button" className="room-catalog-sort-button" onClick={() => setSort(value => value === "popular" ? "name" : value === "name" ? "newest" : "popular")}><Filter size={15}/>{sort === "popular" ? "По умолчанию" : sort === "name" ? "По названию" : "Сначала новые"}<ChevronDown size={14}/></button>
        </div>
        {selectedGame && selectedGame.definition.gameId !== "jeopardy" && <div className="catalog-quick-start"><div><strong>{selectedGame.definition.displayName}</strong><small>{selectedGame.definition.description}</small></div><button className="button primary" disabled={busy} onClick={() => void create(selectedGame)}>{busy ? <LoaderCircle className="spin" size={16}/> : <Play size={16}/>} Быстрый старт без пака</button></div>}
        {sorted.length ? <div className="room-catalog-grid pack-grid catalog-page-pack-grid">
          {sorted.map(({ pack, game }) => {
            const previewing = sheet !== "hidden" && preview?.id === pack.id;
            return <button type="button" className={"room-catalog-card room-catalog-pack" + (previewing ? " previewing" : "")} key={pack.id} disabled={busy && sheet !== "full"} onClick={() => pickPack(pack, game!)}>
              <span className="room-catalog-art pack-art">{pack.previewImage ? <img src={pack.previewImage} alt="" loading="lazy"/> : <FileText size={24}/>}</span>
              <span className="room-catalog-card-copy"><strong>{pack.title}</strong><small>{pack.description || "Пользовательский набор контента"}</small><em>{game!.definition.displayName} · {pack.visibility === "public" ? "Опубликованный пак" : "Доступный пак"} · v{pack.currentVersion}</em></span>
              <span className="room-catalog-card-action">{previewing ? "Нажми ещё раз" : "Подробнее"} <ArrowRight size={15}/></span>
            </button>;
          })}
        </div> : <div className="catalog-empty"><FileText size={20}/><p>{normalizedQuery ? "Ничего не найдено." : gameFilter === "all" ? "Паков пока нет. Выбери режим выше, чтобы запустить игру без пака." : "Паков для этого режима пока нет. Можно запустить игру без пака."}</p></div>}
        {error && <div className="inline-error"><X size={15}/>{error}</div>}
      </section>
    </main>
    <aside className="pack-sheet" data-sheet={sheet} aria-hidden={sheet === "hidden"} role="dialog" aria-label="Выбранный пак">
      <span className="pack-sheet-grip" aria-hidden="true"/>
      <div className="pack-sheet-peek">
        <button type="button" className="icon-button pack-sheet-close" onClick={() => setSheet("hidden")} aria-label="Закрыть"><X size={18}/></button>
        {preview && <div className="pack-peek">
          <PackInfo pack={preview} gameName={previewGame?.definition.displayName}/>
          <div className="pack-peek-actions">
            <label className="field pack-sheet-name"><span>ИМЯ ДЛЯ КОМНАТЫ</span><input value={name} onChange={event => setName(event.target.value)} placeholder="Как тебя называть?" maxLength={24}/></label>
            <button type="button" className="button primary" disabled={busy} onClick={() => { setSheet("full"); void create(previewGame, [preview.id]); }}><Plus size={16}/> Создать комнату</button>
            <small>Нажми на пак ещё раз — комната создастся сразу</small>
            {error && <div className="inline-error"><X size={15}/>{error}</div>}
          </div>
        </div>}
      </div>
      <div className="pack-sheet-full" aria-live="polite"><LoaderCircle className="spin" size={30}/><strong>Создаём комнату…</strong><span>{preview?.title}</span></div>
    </aside>
  </>;
}


type ContentStudioProps = { account: Account | null; games: Game[]; onOpen: (path: string) => void; onBack: () => void; locale: "ru" | "en" };

function ContentStudio(props: ContentStudioProps) {
  return <MediaLibraryProvider><ContentStudioInner {...props}/></MediaLibraryProvider>;
}

function ContentStudioInner({ account, games, onOpen, onBack, locale }: ContentStudioProps) {
  const [items, setItems] = useState<ContentItem[]>([]);
  const [query, setQuery] = useState("");
  const [typeFilter, setTypeFilter] = useState("all");
  const [sort, setSort] = useState<"updated" | "name">("updated");
  const [builder, setBuilder] = useState<"alias" | "quiz" | "whoami" | "jeopardy" | "dubbing" | null>(null);
  const [quizInitialId, setQuizInitialId] = useState<string | null>(null);
  const [title, setTitle] = useState("");
  const [description, setDescription] = useState("");
  const [wordsText, setWordsText] = useState("");
  const [editingId, setEditingId] = useState<string | null>(null);
  const [expectedVersion, setExpectedVersion] = useState(1);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [pendingDelete, setPendingDelete] = useState<string | null>(null);

  const load = useCallback(async () => {
    if (!account) return;
    setItems(await api<ContentItem[]>("/api/v1/content"));
  }, [account]);
  useEffect(() => { void load().catch(e => setError(prettyError(e))); }, [load]);
  const reset = () => { setTitle(""); setDescription(""); setWordsText(""); setEditingId(null); setExpectedVersion(1); setError(""); };
  const selectedItem = items.find(item => item.id === editingId);
  const isPublished = selectedItem?.status.toLowerCase() === "published";

  const edit = async (item: ContentItem) => {
    setError("");
    if (item.contentTypeId === "whoami.identities") { setQuizInitialId(item.id); setBuilder("whoami"); return; }
    if (item.contentTypeId === "jeopardy.board") { setQuizInitialId(item.id); setBuilder("jeopardy"); return; }
    if (item.contentTypeId === "dubbing.scenes") { setQuizInitialId(item.id); setBuilder("dubbing"); return; }
    if (item.contentTypeId === "quiz.questions") {
      setQuizInitialId(item.id);
      setBuilder("quiz");
      return;
    }
    setBusy(true);
    try {
      const document = await api<ContentDocument>("/api/v1/content/" + item.id);
      setEditingId(item.id);
      setExpectedVersion(document.item.currentVersion);
      setTitle(document.item.title);
      setDescription(document.item.description ?? "");
      setWordsText((document.payload.words ?? []).map(word => word.text).join("\n"));
      setBuilder("alias");
    } catch (e) { setError(prettyError(e)); }
    finally { setBusy(false); }
  };

  const togglePublication = async (item: ContentItem) => {
    setBusy(true); setError("");
    try {
      await api("/api/v1/content/" + item.id + (item.status.toLowerCase() === "published" ? "/unpublish" : "/publish"), {
        method: "POST",
        body: item.status.toLowerCase() === "published" ? undefined : JSON.stringify({ visibility: "public" })
      });
      await load();
    } catch (e) { setError(prettyError(e)); }
    finally { setBusy(false); }
  };

  const remove = async (item: ContentItem) => {
    if (pendingDelete !== item.id) { setPendingDelete(item.id); return; }
    setBusy(true); setError("");
    try {
      await api("/api/v1/content/" + item.id, { method: "DELETE" });
      setPendingDelete(null);
      if (editingId === item.id) { reset(); setBuilder(null); }
      await load();
    } catch (e) { setError(prettyError(e)); }
    finally { setBusy(false); }
  };

  const play = async (item: ContentItem) => {
    const game = games.find(candidate => candidate.definition.supportedContentTypeIds?.includes(item.contentTypeId));
    
    const displayName = localStorage.getItem("okparty-name")?.trim();
    if (!game) { setError("Для этого пака пока нет подходящего игрового режима."); return; }
    if (!displayName) { setError("Сначала укажи имя на главной странице, затем возвращайся в Studio."); return; }
    setBusy(true); setError("");
    try {
      const result = await api<{ room: Room }>("/api/v1/rooms", {
        method: "POST",
        body: JSON.stringify({
          gameId: game.definition.gameId,
          hostDisplayName: displayName,
          
          contentPackIds: [item.id],
          hostIsBigScreen: false,
          hostParticipatesAsPlayer: Boolean(game.definition.capabilities & 8),
          settings: game.defaultSettings ?? {}
        })
      });
      onOpen("/room/" + result.room.code);
    } catch (e) { setError(prettyError(e)); }
    finally { setBusy(false); }
  };

  const save = async () => {
    const words = wordsText.split(/\r?\n/).map(line => ({ text: line.trim() })).filter(word => word.text);
    if (!title.trim()) { setError("Добавь название пака."); return; }
    if (!words.length) { setError("Добавь хотя бы одно слово."); return; }
    setBusy(true); setError("");
    try {
      const payload = { title: title.trim(), description: description.trim() || null, payload: { words } };
      if (editingId) await api("/api/v1/content/" + editingId, { method: "PUT", body: JSON.stringify({ ...payload, expectedVersion }) });
      else await api("/api/v1/content", { method: "POST", body: JSON.stringify({ contentTypeId: "alias.words", ...payload }) });
      reset(); setBuilder(null); await load();
    } catch (e) { setError(prettyError(e)); }
    finally { setBusy(false); }
  };

  if (builder === "whoami") return <WhoAmIContentStudio account={account} initialItemId={quizInitialId} onBack={() => { setBuilder(null); setQuizInitialId(null); void load(); }}/>;
  if (builder === "quiz") return <QuizContentStudio account={account} initialItemId={quizInitialId} onBack={() => { setBuilder(null); setQuizInitialId(null); void load(); }}/>;
  if (builder === "jeopardy") return <JeopardyContentStudio account={account} initialItemId={quizInitialId} locale={locale} onBack={() => { setBuilder(null); setQuizInitialId(null); void load(); }}/>;
  if (builder === "dubbing") return <DubbingContentStudio account={account} initialItemId={quizInitialId} onBack={() => { setBuilder(null); setQuizInitialId(null); void load(); }}/>;
  if (builder === "alias") return <main className="studio-wrap studio-builder-wrap">
    <button className="back-link" onClick={() => { reset(); setBuilder(null); }}><ArrowLeft size={16}/> Назад к моим пакам</button>
    <div className="studio-heading"><div><div className="eyebrow">ALIAS BUILDER</div><h1>{editingId ? "Редактирование " : "Создай свой "}<em>пак.</em></h1><p>Собери набор слов, который появится в твоей коллекции и будет доступен в комнате.</p></div></div>
    {!account ? <section className="studio-login"><LockKeyhole size={24}/><h2>Нужен аккаунт OkParty</h2><p>Сохранять собственные паки можно после входа.</p></section> : <section className="studio-editor studio-editor-single">
      <div className="editor-title"><div><div className="eyebrow">{editingId ? "РЕДАКТИРОВАНИЕ" : "НОВЫЙ НАБОР"}</div><h2>{editingId ? "Измени свой пак" : "Создать пак слов"}</h2></div><span className="private-pill"><LockKeyhole size={12}/> {isPublished ? "Опубликован" : "Приватный"}</span></div>
      <label className="field"><span>НАЗВАНИЕ</span><input value={title} onChange={e => setTitle(e.target.value)} placeholder="Например, Наши приколы" maxLength={100}/></label>
      <label className="field"><span>ОПИСАНИЕ</span><input value={description} onChange={e => setDescription(e.target.value)} placeholder="О чём этот набор?" maxLength={1000}/></label>
      <label className="field"><span>КАРТОЧКИ · ОДНА НА СТРОКУ</span><textarea className="words-editor" value={wordsText} onChange={e => setWordsText(e.target.value)} placeholder={"Банан\nШрек\nОтпуск\nКосмос"}/><small className="editor-hint">Каждое слово или выражение — с новой строки.</small></label>
      <div className="editor-footer"><span>{wordsText.split(/\r?\n/).filter(x => x.trim()).length} слов</span><div>{editingId && <button className="button secondary" onClick={() => { reset(); setBuilder(null); }}>Отмена</button>}{editingId && <button className="button secondary" disabled={busy} onClick={() => selectedItem && void togglePublication(selectedItem)}>{isPublished ? "Сделать приватным" : "Опубликовать"}</button>}<button className="button primary" disabled={busy || isPublished} onClick={save}>{busy ? <LoaderCircle className="spin" size={16}/> : <Check size={16}/>} {editingId ? "Сохранить версию" : "Создать приватный пак"}</button></div></div>
      {isPublished && <p className="editor-hint">Пак опубликован. Чтобы изменить содержимое, сначала сделай его приватным.</p>}
      {error && <div className="inline-error"><X size={15}/>{error}</div>}
    </section>}
  </main>;

  const filtered = items.filter(item => (typeFilter === "all" || item.contentTypeId === typeFilter)
    && (item.title + " " + (item.description ?? "")).toLowerCase().includes(query.trim().toLowerCase()));
  const sorted = [...filtered].sort((a,b) => sort === "name" ? a.title.localeCompare(b.title, "ru") : b.updatedAt.localeCompare(a.updatedAt));
  return <main className="studio-wrap studio-catalog-wrap">
    <button className="back-link" onClick={onBack}><ArrowLeft size={16}/> На главную</button>
    <header className="studio-catalog-header"><div><span className="eyebrow">OKPARTY · STUDIO</span><h1>Твоя <em>коллекция.</em></h1><p>Все твои наборы в одном месте. Выбирай пак для игры или открывай его конструктор.</p></div></header>
    {!account ? <section className="studio-login"><div className="waiting-icon"><LockKeyhole size={24}/></div><h2>Нужен аккаунт OkParty</h2><p>Создавать и хранить собственные паки можно после входа.</p><a className="button primary" href="/api/v1/auth/google"><LogIn size={16}/> Войти через Google</a></section> : <>
      <div className="studio-catalog-toolbar"><label className="room-catalog-search"><Search size={18}/><input value={query} onChange={e=>setQuery(e.target.value)} placeholder="Найти свой пак…"/></label><button className="room-catalog-sort-button" onClick={() => setSort(value => value === "updated" ? "name" : "updated")}><Filter size={16}/>{sort === "updated" ? "Сначала новые" : "По названию"}<ChevronDown size={14}/></button></div>
      <div className="studio-type-chips"><button className={typeFilter==="all"?"active":""} onClick={()=>setTypeFilter("all")}><Layers size={15}/> Все мои паки</button><button className={typeFilter==="alias.words"?"active":""} onClick={()=>setTypeFilter("alias.words")}><Clapperboard size={15}/> Alias</button><button className={typeFilter==="quiz.questions"?"active":""} onClick={()=>setTypeFilter("quiz.questions")}><Brain size={15}/> Quiz</button><button className={typeFilter==="whoami.identities"?"active":""} onClick={()=>setTypeFilter("whoami.identities")}><Users size={15}/> Кто я?</button><button className={typeFilter==="jeopardy.board"?"active":""} onClick={()=>setTypeFilter("jeopardy.board")}><Gamepad2 size={15}/> Своя игра</button><button className={typeFilter==="dubbing.scenes"?"active":""} onClick={()=>setTypeFilter("dubbing.scenes")}><Clapperboard size={15}/> Дубляж</button></div>
      <section className="studio-owned-section"><div className="room-catalog-section-title"><div><span className="eyebrow">ТВОЯ БИБЛИОТЕКА</span><h2>Мои паки</h2></div><small>{sorted.length} наборов</small></div>
        <div className="studio-owned-grid">
          {typeFilter === "alias.words" && <button type="button" className="studio-owned-card studio-create-card" disabled={busy} onClick={() => { reset(); setBuilder("alias"); }}><div className="studio-owned-art alias"><Plus size={27}/><span>ALIAS</span></div><div className="studio-owned-copy"><div className="studio-owned-meta"><span>НОВЫЙ НАБОР</span></div><h3>Создать пак Alias</h3><p>Добавь слова и выражения для своей компании.</p></div><span className="studio-create-arrow"><Plus size={22}/></span></button>}
          {typeFilter === "whoami.identities" && <button type="button" className="studio-owned-card studio-create-card" disabled={busy} onClick={() => { setQuizInitialId(null); setBuilder("whoami"); }}><div className="studio-owned-art whoami"><Plus size={27}/><span>WHO AM I</span></div><div className="studio-owned-copy"><div className="studio-owned-meta"><span>НОВЫЙ НАБОР</span></div><h3>Создать набор «Кто я?»</h3><p>Добавь персонажей и понятия для угадывания.</p></div><span className="studio-create-arrow"><Plus size={22}/></span></button>}
          {typeFilter === "jeopardy.board" && <button type="button" className="studio-owned-card studio-create-card" disabled={busy} onClick={() => { setQuizInitialId(null); setBuilder("jeopardy"); }}><div className="studio-owned-art quiz"><Plus size={27}/><span>JEOPARDY</span></div><div className="studio-owned-copy"><div className="studio-owned-meta"><span>НОВОЕ ТАБЛО</span></div><h3>Создать свою игру</h3><p>Добавь категории, вопросы, стоимость и медиа.</p></div><span className="studio-create-arrow"><Plus size={22}/></span></button>}
          {typeFilter === "dubbing.scenes" && <button type="button" className="studio-owned-card studio-create-card" disabled={busy} onClick={() => { setQuizInitialId(null); setBuilder("dubbing"); }}><div className="studio-owned-art quiz"><Plus size={27}/><span>DUBBING</span></div><div className="studio-owned-copy"><div className="studio-owned-meta"><span>НОВЫЙ ПАК</span></div><h3>Создать пак дубляжа</h3><p>Добавь видео, роли и реплики с таймкодами.</p></div><span className="studio-create-arrow"><Plus size={22}/></span></button>}
          {typeFilter === "quiz.questions" && <button type="button" className="studio-owned-card studio-create-card" disabled={busy} onClick={() => { setQuizInitialId(null); setBuilder("quiz"); }}><div className="studio-owned-art quiz"><Plus size={27}/><span>QUIZ</span></div><div className="studio-owned-copy"><div className="studio-owned-meta"><span>НОВЫЙ НАБОР</span></div><h3>Создать квиз</h3><p>Составь вопросы, варианты и правильные ответы.</p></div><span className="studio-create-arrow"><Plus size={22}/></span></button>}
          {sorted.map(item => {
          const dubbing = item.contentTypeId === "dubbing.scenes";
          const jeopardy = item.contentTypeId === "jeopardy.board";
          const quiz = item.contentTypeId === "quiz.questions";
          const whoami = item.contentTypeId === "whoami.identities";
          const published = item.status.toLowerCase() === "published";
          const gameName = dubbing ? "Дубляж" : jeopardy ? "Своя игра" : whoami ? "WhoAmI" : quiz ? "Quiz" : "Alias";
          return <article className="studio-owned-card" key={item.id}>
            <div className={"studio-owned-art "+(jeopardy?"quiz":whoami?"whoami":quiz?"quiz":"alias")}>{jeopardy?<Gamepad2 size={27}/>:whoami?<Users size={27}/>:quiz?<Brain size={27}/>:<Clapperboard size={27}/>}<span>{gameName}</span></div>
            <div className="studio-owned-copy"><div className="studio-owned-meta"><span>{gameName}</span><span>v{item.currentVersion}</span><span className={published?"published":""}>{published?"Опубликован":"Приватный"}</span></div><h3>{item.title}</h3><p>{item.description || (jeopardy?"Табло категорий и вопросов":quiz?"Набор вопросов для викторины":"Набор слов для Alias")}</p></div>
            <div className="studio-owned-actions">
              <button className="button primary" disabled={busy} onClick={() => void play(item)}><Play size={14}/> Играть</button>
              <button className="button secondary" disabled={busy} onClick={() => void togglePublication(item)}>{published?<><Lock size={14}/> Сделать приватным</>:<><Unlock size={14}/> Опубликовать</>}</button>
              <button className="studio-icon-action" disabled={busy} onClick={() => void edit(item)} title="Редактировать"><Pencil size={16}/></button>
              <button className={"studio-icon-action danger"+(pendingDelete===item.id?" armed":"")} disabled={busy} onClick={() => void remove(item)} title={pendingDelete===item.id?"Нажми ещё раз для удаления":"Удалить"}><Trash2 size={16}/>{pendingDelete===item.id&&<span>Подтвердить</span>}</button>
            </div>
          </article>;
        })}{!sorted.length&&<div className="room-catalog-empty">{query?"Ничего не найдено.":"Пока нет своих паков. Создай первый набор!"}</div>}</div>
      </section>
    </>}
    {error && <div className="inline-error"><X size={15}/>{error}</div>}
  </main>;
}

function JoinPage({ code, onJoined, onBack }: { code: string; onJoined: () => void; onBack: () => void }) {
  const [name, setName] = useState(localStorage.getItem("okparty-name") ?? "");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  useEffect(() => {
    api(`/api/v1/rooms/${code}/me`).then(() => onJoined()).catch(() => undefined);
  }, [code, onJoined]);
  const join = async () => {
    if (!name.trim()) { setError("Введи имя, чтобы друзья узнали тебя."); return; }
    setBusy(true); setError("");
    try {
      await api(`/api/v1/rooms/${code}/members`, { method: "POST", body: JSON.stringify({ displayName: name.trim() }) });
      localStorage.setItem("okparty-name", name.trim()); onJoined();
    } catch (e) { setError(prettyError(e)); } finally { setBusy(false); }
  };
  return <main className="room-wrap join-wrap">
    <button className="back-link" onClick={onBack}><ArrowLeft size={16}/> На главную</button>
    <section className="join-card"><div className="waiting-icon"><Users size={25}/></div><div className="eyebrow">ТЕБЯ ПРИГЛАСИЛИ</div><h1>Вход в комнату <em>{code}</em></h1><p>Остался один шаг — представься компании.</p><label className="field"><span>ТВОЁ ИМЯ</span><input value={name} onChange={e => setName(e.target.value)} placeholder="Как тебя называть?" maxLength={24}/></label>{error && <div className="inline-error"><X size={15}/>{error}</div>}<button className="button primary wide" disabled={busy} onClick={join}>{busy ? <LoaderCircle className="spin" size={17}/> : <>Войти в комнату <ArrowRight size={17}/></>}</button><span className="minimum-note"><LockKeyhole size={12}/> Гостевой вход — без регистрации</span></section>
  </main>;
}

function RoomPage({ code, games, account, onBack, locale }: { code: string; games: Game[]; account: Account | null; onBack: () => void; locale:"ru"|"en" }) {
  const [room, setRoom] = useState<Room | null>(null);
  const [planPlayerLimit, setPlanPlayerLimit] = useState(6);
  const [upgradePromptOpen, setUpgradePromptOpen] = useState(false);
  const [me, setMe] = useState<Member | null>(null);
  const [session, setSession] = useState<Session | null>(null);
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const [leaveArmed, setLeaveArmed] = useState(false);
  const [roomCodeCopied, setRoomCodeCopied] = useState(false);
  const [inviteCopied, setInviteCopied] = useState(false);
  const [settingsOpen, setSettingsOpen] = useState(false);
  const [settingsRender, setSettingsRender] = useState(false);
  useEffect(() => {
    let alive = true;
    api<{ planPlayerLimit: number }>(`/api/v1/rooms/${code}/capacity`)
      .then(result => { if (alive) setPlanPlayerLimit(result.planPlayerLimit); })
      .catch(() => { if (alive) setPlanPlayerLimit(6); });
    return () => { alive = false; };
  }, [code]);
  useEffect(() => {
    if (settingsOpen) { setSettingsRender(true); return; }
    const t = window.setTimeout(() => setSettingsRender(false), 260);
    return () => window.clearTimeout(t);
  }, [settingsOpen]);
  useEffect(() => {
    if (!settingsOpen) return;
    const onKey = (e: KeyboardEvent) => { if (e.key === "Escape") setSettingsOpen(false); };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [settingsOpen]);
  const [sheetMode, setSheetMode] = useState<"full" | "docked" | "peek">("full");
  const [catalogRender, setCatalogRender] = useState(false);
  const [previewPackId, setPreviewPackId] = useState<string | null>(null);
  const [sheetTop, setSheetTop] = useState(76);
  const sheetRef = useRef<HTMLElement | null>(null);
  const onBackRef = useRef(onBack);
  useEffect(() => { onBackRef.current = onBack; }, [onBack]);
  useEffect(() => {
    if (sheetMode !== "full") { setCatalogRender(true); return; }
    const t = window.setTimeout(() => setCatalogRender(false), 640);
    return () => window.clearTimeout(t);
  }, [sheetMode]);
  useEffect(() => {
    document.body.classList.toggle("lobby-sheet-open", sheetMode !== "full");
    return () => document.body.classList.remove("lobby-sheet-open");
  }, [sheetMode]);
  useEffect(() => {
    if (sheetMode === "full") return;
    const onKey = (e: KeyboardEvent) => { if (e.key === "Escape") setSheetMode(mode => mode === "peek" ? "docked" : "full"); };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [sheetMode]);
  useEffect(() => {
    if (sheetMode !== "full") return;
    const measure = () => { const el = sheetRef.current; if (el) setSheetTop(el.getBoundingClientRect().top); };
    measure();
    const settled = window.setTimeout(measure, 520);
    window.addEventListener("resize", measure);
    return () => { window.clearTimeout(settled); window.removeEventListener("resize", measure); };
  }, [room?.status, sheetMode]);
  const [catalogQuery, setCatalogQuery] = useState("");
  const [catalogGameFilter, setCatalogGameFilter] = useState("all");
  const [catalogSort, setCatalogSort] = useState<"popular" | "name" | "newest">("popular");
  const [reportingPack, setReportingPack] = useState<ContentItem | null>(null);
  const [reportReason, setReportReason] = useState("inappropriate");
  const [reportDetails, setReportDetails] = useState("");
  const [reportBusy, setReportBusy] = useState(false);
  const [teamPickerOpen, setTeamPickerOpen] = useState<string | null>(null);
  const draftsDirty = useRef(false);
  const saveInFlight = useRef(false);
  const saveAgain = useRef(false);
  const saveActivityRef = useRef<() => Promise<void>>(async () => undefined);
  const refreshSequence = useRef(0);
  const [clockNow, setClockNow] = useState(Date.now());
  const [draftSettings, setDraftSettings] = useState<AliasSettings>({ roundDurationSeconds: 60, targetScore: 30, teamCount: 2, teamOneName: "Команда 1", teamTwoName: "Команда 2", teamThreeName: "Команда 3", teamFourName: "Команда 4", teamFiveName: "Команда 5", teamSixName: "Команда 6", teamSevenName: "Команда 7", teamEightName: "Команда 8", skipPenalty: false, completeLastWordAfterTimeout: true });
  const [draftHostParticipates, setDraftHostParticipates] = useState(true);
  const [draftQuizSettings, setDraftQuizSettings] = useState({ questionTimeSeconds: 20, pointsPerQuestion: 1000, shuffleQuestions: true, speedBonusEnabled: true, speedBonusMaxPoints: 500, streakBonusEnabled: true, streakBonusEvery: 3, streakBonusPoints: 250, hostConfirmsNextQuestion: true, nextQuestionDelaySeconds: 5 });
  const [draftWhoAmISettings, setDraftWhoAmISettings] = useState({ limitAttempts: true, maxAttempts: 5 });
  const [draftJeopardySettings, setDraftJeopardySettings] = useState({ questionSelectionSeconds: 20, allowFalseStarts: false, buzzWindowSeconds: 8, answerWindowSeconds: 45, answerRevealSeconds: 5, wrongAnswerPenalty: true });
  const [draftDubbingSettings, setDraftDubbingSettings] = useState({ performanceMode: "parallel", participationMode: "by-line" });
    const [draftGameId, setDraftGameId] = useState("");
  
  const [draftContentPackIds, setDraftContentPackIds] = useState<string[]>([]);
  const [availablePacks, setAvailablePacks] = useState<ContentItem[]>([]);
  const [ownedPackIds, setOwnedPackIds] = useState<string[]>([]);
  const appliedSessionVersion = useRef(-1);
  const appliedSessionKey = useRef("");
  const refresh = useCallback(async () => {
    const requestSequence = ++refreshSequence.current;
    const result = await api<{ room: Room; member: Member }>(`/api/v1/rooms/${code}/me`);
    if (requestSequence !== refreshSequence.current) return;
    const nextSessionKey = result.room.id + ":" + result.room.gameId;
    if (appliedSessionKey.current !== nextSessionKey) {
      appliedSessionKey.current = nextSessionKey;
      appliedSessionVersion.current = -1;
    }
    setRoom(result.room); setMe(result.member);
    if (result.room.status === "InGame") {
      const current = await api<Session>(`/api/v1/rooms/${code}/game`);
      if (requestSequence !== refreshSequence.current) return;
      const version = Number(current.version ?? 0);
      if (version >= appliedSessionVersion.current) {
        appliedSessionVersion.current = version;
        setSession(current);
      }
    } else {
      appliedSessionVersion.current = -1;
      setSession(null);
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
    const refreshTimer = { current: 0 as number | null };
    const sync = (message?: { version?: number }) => {
      if (disposed) return;
      if (typeof message?.version === "number" && message.version <= appliedSessionVersion.current) return;
      if (refreshTimer.current !== null) window.clearTimeout(refreshTimer.current);
      refreshTimer.current = window.setTimeout(() => {
        refreshTimer.current = null;
        if (!disposed) void refresh().catch(e => setError(prettyError(e)));
      }, 120);
    };
    const closed = () => { if (!disposed) onBackRef.current(); };
    connection.on("RoomClosed", closed);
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
      if (refreshTimer.current !== null) window.clearTimeout(refreshTimer.current);
      connection.off("RoomClosed", closed);
      connection.off("RoomChanged", sync);
      connection.off("RoomGameStarted", sync);
      connection.off("GameVersionAdvanced", sync);
      connection.off("GameEvent", sync);
      void connection.stop();
    };
  }, [code, refresh]);
  useEffect(() => { const timer = window.setInterval(() => setClockNow(Date.now()), 250); return () => { window.clearInterval(timer); }; }, []);
  useEffect(() => {
    const activeBigScreen = Boolean(me?.isBigScreen && session?.state);
    document.body.classList.toggle("alias-bigscreen-active", activeBigScreen);
    return () => document.body.classList.remove("alias-bigscreen-active");
  }, [me?.isBigScreen, session?.state]);
  useEffect(() => { let alive = true; void Promise.all([api<ContentItem[]>("/api/v1/content").catch(() => []), api<ContentItem[]>("/api/v1/content/discover?limit=100").catch(() => [])]).then(([owned, published]) => { if (!alive) return; const merged = new Map<string, ContentItem>(); [...owned, ...published].forEach(item => merged.set(item.id, item)); setOwnedPackIds(owned.map(item => item.id)); setAvailablePacks([...merged.values()]); }); return () => { alive = false; }; }, []);
  useEffect(() => {
    if (!room || draftsDirty.current) return;
    setDraftSettings({ roundDurationSeconds: Number(room.settings?.roundDurationSeconds ?? 60), targetScore: Number(room.settings?.targetScore ?? 30), teamCount: Number(room.settings?.teamCount ?? 2), teamOneName: String(room.settings?.teamOneName ?? "Команда 1"), teamTwoName: String(room.settings?.teamTwoName ?? "Команда 2"), teamThreeName: String(room.settings?.teamThreeName ?? "Команда 3"), teamFourName: String(room.settings?.teamFourName ?? "Команда 4"), teamFiveName: String(room.settings?.teamFiveName ?? "Команда 5"), teamSixName: String(room.settings?.teamSixName ?? "Команда 6"), teamSevenName: String(room.settings?.teamSevenName ?? "Команда 7"), teamEightName: String(room.settings?.teamEightName ?? "Команда 8"), skipPenalty: Boolean(room.settings?.skipPenalty ?? false), completeLastWordAfterTimeout: Boolean(room.settings?.completeLastWordAfterTimeout ?? true) });
    setDraftQuizSettings({ questionTimeSeconds: Number(room.settings?.questionTimeSeconds ?? 20), pointsPerQuestion: Number(room.settings?.pointsPerQuestion ?? 1000), shuffleQuestions: Boolean(room.settings?.shuffleQuestions ?? true), speedBonusEnabled: Boolean(room.settings?.speedBonusEnabled ?? true), speedBonusMaxPoints: Number(room.settings?.speedBonusMaxPoints ?? 500), streakBonusEnabled: Boolean(room.settings?.streakBonusEnabled ?? true), streakBonusEvery: Number(room.settings?.streakBonusEvery ?? 3), streakBonusPoints: Number(room.settings?.streakBonusPoints ?? 250), hostConfirmsNextQuestion: Boolean(room.settings?.hostConfirmsNextQuestion ?? true), nextQuestionDelaySeconds: Number(room.settings?.nextQuestionDelaySeconds ?? 5) });
    setDraftWhoAmISettings({ limitAttempts: Boolean(room.settings?.limitAttempts ?? true), maxAttempts: Number(room.settings?.maxAttempts ?? 5) });
    setDraftJeopardySettings({ questionSelectionSeconds: Number(room.settings?.questionSelectionSeconds ?? 20), allowFalseStarts: Boolean(room.settings?.allowFalseStarts ?? false), buzzWindowSeconds: Number(room.settings?.buzzWindowSeconds ?? 8), answerWindowSeconds: Number(room.settings?.answerWindowSeconds ?? 45), answerRevealSeconds: Number(room.settings?.answerRevealSeconds ?? 5), wrongAnswerPenalty: Boolean(room.settings?.wrongAnswerPenalty ?? true) });
    setDraftDubbingSettings({ performanceMode: String(room.settings?.participationMode ?? "by-line") === "by-line" ? "parallel" : String(room.settings?.performanceMode ?? "sequential"), participationMode: String(room.settings?.participationMode ?? "by-line") });
    setDraftHostParticipates(room.hostParticipatesAsPlayer);
    setDraftGameId(room.gameId);
    
    setDraftContentPackIds(room.contentPacks?.map(pack => pack.contentId) ?? []);
  }, [room?.code, room?.gameId]);
  const selectedActivity = games.find(game => game.definition.gameId === draftGameId);
  const openCatalog = () => { setPreviewPackId(null); setSheetMode("docked"); };
  const closeCatalog = () => setSheetMode("full");
  
  const compatiblePacks = availablePacks.filter(pack => selectedActivity?.definition.supportedContentTypeIds?.includes(pack.contentTypeId));
  const chooseActivity = (game: Game, contentPackId?: string) => {
    
    
    const changingGame = draftGameId !== game.definition.gameId;
    setDraftGameId(game.definition.gameId);
    
    if (changingGame) setDraftHostParticipates(Boolean(game.definition.capabilities & 8));
    setDraftContentPackIds(contentPackId ? [contentPackId] : []);
    if (changingGame && game.definition.gameId === "quiz") {
      const defaults = game.defaultSettings ?? {};
      setDraftQuizSettings({
        questionTimeSeconds: Number(defaults.questionTimeSeconds ?? 20),
        pointsPerQuestion: Number(defaults.pointsPerQuestion ?? 1000),
        shuffleQuestions: Boolean(defaults.shuffleQuestions ?? true),
        speedBonusEnabled: Boolean(defaults.speedBonusEnabled ?? true),
        speedBonusMaxPoints: Number(defaults.speedBonusMaxPoints ?? 500),
        streakBonusEnabled: Boolean(defaults.streakBonusEnabled ?? true),
        streakBonusEvery: Number(defaults.streakBonusEvery ?? 3),
        streakBonusPoints: Number(defaults.streakBonusPoints ?? 250),
        hostConfirmsNextQuestion: Boolean(defaults.hostConfirmsNextQuestion ?? true),
        nextQuestionDelaySeconds: Number(defaults.nextQuestionDelaySeconds ?? 5)
      });
    }
    if (changingGame && game.definition.gameId === "alias") {
      const defaults = game.defaultSettings ?? {};
      setDraftSettings(current => ({ ...current,
        roundDurationSeconds: Number(defaults.roundDurationSeconds ?? 60),
        targetScore: Number(defaults.targetScore ?? 30),
        teamCount: Number(defaults.teamCount ?? 2)
      }));
    }
    if (changingGame && game.definition.gameId === "jeopardy") { const d=game.defaultSettings??{}; setDraftJeopardySettings({questionSelectionSeconds:Number(d.questionSelectionSeconds??20),allowFalseStarts:Boolean(d.allowFalseStarts??false),buzzWindowSeconds:Number(d.buzzWindowSeconds??8),answerWindowSeconds:Number(d.answerWindowSeconds??45),answerRevealSeconds:Number(d.answerRevealSeconds??5),wrongAnswerPenalty:Boolean(d.wrongAnswerPenalty??true)}); }
    if (changingGame && game.definition.gameId === "dubbing") { const d=game.defaultSettings??{}; setDraftDubbingSettings({performanceMode:String(d.participationMode??"by-line")==="by-line"?"parallel":String(d.performanceMode??"sequential"),participationMode:String(d.participationMode??"by-line")}); }
    if (changingGame && game.definition.gameId === "whoami") {
      const defaults = game.defaultSettings ?? {};
      setDraftWhoAmISettings({ limitAttempts: Boolean(defaults.limitAttempts ?? true), maxAttempts: Number(defaults.maxAttempts ?? 5) });
    }
    draftsDirty.current = true;
    setError("");
  };
  const applyPack = (pack: ContentItem, game: Game) => {
    setDraftContentPackIds([pack.id]);
    if (draftGameId !== game.definition.gameId) chooseActivity(game, pack.id); else draftsDirty.current = true;
    closeCatalog();
  };
  const previewPack = availablePacks.find(pack => pack.id === previewPackId) ?? null;
  const previewGame = previewPack ? games.find(game => game.definition.supportedContentTypeIds?.includes(previewPack.contentTypeId)) : undefined;
  const catalogGames = games.filter(game => (game.definition.displayName + " " + game.definition.description).toLowerCase().includes(catalogQuery.trim().toLowerCase()));
  const catalogPacks = availablePacks.filter(pack => games.some(game => game.definition.supportedContentTypeIds?.includes(pack.contentTypeId))
    && (catalogGameFilter === "all" || games.find(game => game.definition.gameId === catalogGameFilter)?.definition.supportedContentTypeIds?.includes(pack.contentTypeId))
    && (pack.title + " " + (pack.description ?? "")).toLowerCase().includes(catalogQuery.trim().toLowerCase()));
  const sortedCatalogGames = [...catalogGames].sort((a,b) => catalogSort === "name" ? a.definition.displayName.localeCompare(b.definition.displayName, "ru") : 0);
  const sortedCatalogPacks = [...catalogPacks].sort((a,b) => catalogSort === "name" ? a.title.localeCompare(b.title, "ru") : catalogSort === "newest" ? b.updatedAt.localeCompare(a.updatedAt) : 0);
  const currentPackTitles = room?.contentPacks?.map(pack => pack.title) ?? [];
  const submitContentReport = async () => {
    if (!reportingPack) return;
    setReportBusy(true); setError("");
    try {
      await api(`/api/v1/content/${reportingPack.id}/report`, { method: "POST", body: JSON.stringify({ reason: reportReason, details: reportDetails.trim() || null }) });
      setReportingPack(null); setReportDetails("");
    } catch (e) { setError(prettyError(e)); }
    finally { setReportBusy(false); }
  };
  const copyText = async (value: string) => {
    try {
      if (navigator.clipboard?.writeText) await navigator.clipboard.writeText(value);
      else {
        const field = document.createElement("textarea");
        field.value = value;
        field.setAttribute("readonly", "");
        field.style.position = "fixed";
        field.style.opacity = "0";
        document.body.appendChild(field);
        field.select();
        const copied = document.execCommand("copy");
        field.remove();
        if (!copied) throw new Error("Браузер не разрешил копирование");
      }
      return true;
    } catch (e) { setError(prettyError(e)); return false; }
  };
  const copy = async () => {
    if (await copyText(`${location.origin}/join/${code}`)) {
      setInviteCopied(true);
      window.setTimeout(() => setInviteCopied(false), 1800);
    }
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
    if (!selectedActivity) return;
    if (saveInFlight.current) { saveAgain.current = true; return; }
    saveInFlight.current = true; setError("");
    try {
      const settings = draftGameId === "alias" ? draftSettings : draftGameId === "quiz" ? draftQuizSettings : draftGameId === "whoami" ? draftWhoAmISettings : draftGameId === "jeopardy" ? draftJeopardySettings : draftGameId === "dubbing" ? draftDubbingSettings : selectedActivity.defaultSettings ?? {};
      draftsDirty.current = false;
      const updated = await api<Room>(`/api/v1/rooms/${code}/activity`, {
        method: "PUT",
        body: JSON.stringify({
          gameId: draftGameId,
          
          contentPackIds: draftContentPackIds,
          hostParticipatesAsPlayer: draftHostParticipates,
          settings
        })
      });
      setRoom(updated);
    } catch (e) { setError(prettyError(e)); } finally { saveInFlight.current = false; if (saveAgain.current) { saveAgain.current = false; window.setTimeout(() => void saveActivityRef.current(), 0); } }
  };
  saveActivityRef.current = saveActivity;
  useEffect(() => {
    if (!room || !me || me.role !== "Host" || room.status !== "Waiting" || !draftsDirty.current) return;
    const timer = window.setTimeout(() => { void saveActivity(); }, 650);
    return () => window.clearTimeout(timer);
  }, [draftGameId, draftContentPackIds, draftSettings, draftQuizSettings, draftWhoAmISettings, draftJeopardySettings, draftDubbingSettings, draftHostParticipates, room?.status, me?.memberId]);

  const setGameRole = async (memberId: string, gameRole: string | null) => {
    if (!room || room.gameId !== "jeopardy") return;
    setBusy(true); setError("");
    try {
      const own = memberId === me?.memberId;
      const path = own ? `/api/v1/rooms/${code}/me/game-role` : `/api/v1/rooms/${code}/members/${memberId}/game-role`;
      const updated = await api<Room | { room: Room }>(path, { method: "POST", body: JSON.stringify({ gameRole }) });
      const nextRoom = "room" in updated ? updated.room : updated;
      setRoom(nextRoom);
      if (own) setMe(nextRoom.members.find(member => member.memberId === memberId) ?? me);
    } catch (e) { setError(prettyError(e)); }
    finally { setBusy(false); }
  };
  const assignTeam = async (memberId: string, teamId: string) => {
    setBusy(true); setError("");
    try {
      const path = memberId === me?.memberId ? `/api/v1/rooms/${code}/me/team` : `/api/v1/rooms/${code}/members/${memberId}/team`;
      setRoom(await api<Room>(path, { method: "POST", body: JSON.stringify({ teamId: teamId || null }) }));
      setTeamPickerOpen(null);
    } catch (e) { setError(prettyError(e)); }
    finally { setBusy(false); }
  };
  const removeTeam = async (teamIndex: number) => {
    if (!isHost || !room || teamCount <= 2) return;
    setBusy(true); setError("");
    try {
      let updatedRoom = room;
      const fallbackTeam = teamIndex === 0 ? 1 : teamIndex - 1;
      for (const member of room.members.filter(member => !member.isBigScreen && (member.role === "Player" || member.role === "Host"))) {
        if (member.teamId == null) continue;
        const currentTeam = Number(member.teamId);
        const nextTeam = currentTeam === teamIndex ? fallbackTeam : currentTeam > teamIndex ? currentTeam - 1 : currentTeam;
        if (nextTeam === currentTeam) continue;
        const path = member.memberId === me?.memberId ? "/api/v1/rooms/" + code + "/me/team" : "/api/v1/rooms/" + code + "/members/" + member.memberId + "/team";
        updatedRoom = await api<Room>(path, { method: "POST", body: JSON.stringify({ teamId: String(nextTeam) }) });
      }
      setRoom(updatedRoom);
      const keys = ["teamOneName","teamTwoName","teamThreeName","teamFourName","teamFiveName","teamSixName","teamSevenName","teamEightName"] as const;
      const names = keys.map(key => draftSettings[key]).filter((_, index) => index !== teamIndex);
      setDraftSettings(current => ({ ...current, teamCount: teamCount - 1, ...Object.fromEntries(keys.map((key,index) => [key, names[index] ?? ("Команда " + (index+1))])) }));
      draftsDirty.current = true;
    } catch (e) { setError(prettyError(e)); } finally { setBusy(false); }
  };
  const kickMember = async (memberId: string) => {
    // Native confirm dialogs are unreliable or invisible in TV browsers.
    setBusy(true); setError("");
    try {
      const updated = await api<Room>(`/api/v1/rooms/${code}/members/${memberId}`, { method: "DELETE" });
      refreshSequence.current++;
      setRoom(updated);
    }
    catch (e) { setError(prettyError(e)); } finally { setBusy(false); }
  };
  const leaveRoom = async () => {
    setBusy(true); setError("");
    try {
      await api(`/api/v1/rooms/${code}/leave`, { method: "POST", body: "{}" });
      onBack();
    } catch (e) { setError(prettyError(e)); }
    finally { setBusy(false); setLeaveArmed(false); }
  };
  const returnToLobby = async () => {
    setBusy(true); setError("");
    try { const updated = await api<Room>(`/api/v1/rooms/${code}/return-to-lobby`, { method: "POST", body: "{}" }); setRoom(updated); setSession(null); }
    catch (e) { setError(prettyError(e)); } finally { setBusy(false); }
  };
  const start = async () => {
    setBusy(true); setError("");
    try { await api(`/api/v1/rooms/${code}/start`, { method: "POST", body: "{}" }); await refresh(); }
    catch (e) { setError(prettyError(e)); } finally { setBusy(false); }
  };
  const send = async (commandType: "alias.correct" | "alias.skip" | "alias.host.correct" | "alias.host.skip" | "alias.host.pause" | "alias.host.resume" | "alias.start_turn" | "alias.host.review-word" | "alias.host.finish-review" | "quiz.answer" | "quiz.host.next" | "whoami.guess" | "whoami.submit-word" | "whoami.host.reveal" | "jeopardy.host.select" | "jeopardy.buzz" | "jeopardy.host.correct" | "jeopardy.host.wrong" | "jeopardy.host.reveal" | "jeopardy.host.next" | "jeopardy.bid" | "jeopardy.host.closeBidding" | "jeopardy.secret.pass" | "jeopardy.answer.submit" | "jeopardy.host.grade" | "jeopardy.select" | "jeopardy.host.pause" | "jeopardy.host.resume" | "jeopardy.host.skip" | "jeopardy.host.score" | "jeopardy.host.openBuzzer" | "dubbing.roles.select" | "dubbing.host.begin" | "dubbing.recording.submit" | "dubbing.line.claim" | "dubbing.line.release" | "dubbing.recording.delete" | "dubbing.host.next" | "dubbing.host.previous" | "dubbing.host.finish" | "dubbing.host.pause" | "dubbing.host.resume", payload: Record<string, unknown> = {}) => {
    if (!session) return;
    setBusy(true);
    const commandId = createCommandId();
    const submit = (expectedVersion: number) => api(`/api/v1/rooms/${code}/commands`, {
      method: "POST", body: JSON.stringify({ commandId, expectedVersion, commandType, payload })
    });
    try {
      let expectedVersion = session.version;
      for (let attempt = 0; attempt < 3; attempt++) {
        try {
          await submit(expectedVersion);
          break;
        } catch (commandError) {
          const isVersionConflict = commandError instanceof Error && commandError.message === "game.version_conflict";
          if (!commandType.startsWith("dubbing.") || !isVersionConflict || attempt === 2) throw commandError;
          // Parallel takes and role selections can race. Retry with the latest
          // authoritative version while keeping the same idempotency key.
          await refresh();
          const latest = await api<{ version: number }>(`/api/v1/rooms/${code}/game`);
          expectedVersion = latest.version;
        }
      }
      await refresh();
    } catch (e) { setError(prettyError(e)); await refresh().catch(() => undefined); } finally { setBusy(false); }
  };
  if (error && !room) return <main className="room-wrap"><button className="back-link" onClick={onBack}><ArrowLeft size={16}/> На главную</button><div className="error-card"><h2>Не получилось открыть комнату</h2><p>{error}</p><span>Возможно, комната не существует или ты открыл её в другом браузере без своей гостевой cookie.</span></div></main>;
  if (!room || !me) return <main className="center-screen"><LoaderCircle className="spin" size={30}/><p className="muted">Подключаемся к комнате…</p></main>;
  const isHost = me.role === "Host";
  const active = session?.state;
  const myTurn = active?.currentTurnMemberId === me.memberId;
  const playerCount = room.playerCount;
  const effectivePlayerLimit = Math.min(room.maximumPlayers, planPlayerLimit);
  const secondsRemaining = active?.turnEndsAt ? Math.max(0, Math.ceil((new Date(active.turnEndsAt).getTime() - clockNow) / 1000)) : null;
  const aliasTeamNames = active?.teamNames ?? [String(room.settings?.teamOneName ?? "Команда 1"), String(room.settings?.teamTwoName ?? "Команда 2")];
  const copyRoomCode = async () => {
    if (await copyText(code)) {
      setRoomCodeCopied(true);
      window.setTimeout(() => setRoomCodeCopied(false), 1800);
    }
  };

  const teamCount = Math.max(2, Math.min(8, Number(draftSettings.teamCount ?? 2)));
  const teamNames = [draftSettings.teamOneName, draftSettings.teamTwoName, draftSettings.teamThreeName, draftSettings.teamFourName, draftSettings.teamFiveName, draftSettings.teamSixName, draftSettings.teamSevenName, draftSettings.teamEightName];
  const teamParticipants = room.members.filter(member => !member.isBigScreen &&
    (member.role === "Player" || member.role === "Host" && room.hostParticipatesAsPlayer));
  const assignedTeamCounts = Array.from({length: teamCount}, (_, team) =>
    teamParticipants.filter(member => member.teamId === String(team)).length);
  const unassignedPlayers = teamParticipants.filter(member => member.teamId == null).length;
  const teamsReady = playerCount >= teamCount && unassignedPlayers === 0 && assignedTeamCounts.every(count => count > 0);
  const jeopardyRolesReady = room.members.filter(member => !member.isBigScreen).filter(member => member.gameRole === "host").length === 1 && room.members.filter(member => !member.isBigScreen && member.gameRole === "contestant").length >= 2;
   const launchRequirementsMet = playerCount >= room.minimumPlayers && !draftsDirty.current && !saveInFlight.current && (draftGameId !== "alias" || teamsReady) && (draftGameId !== "quiz" && draftGameId !== "jeopardy" || draftContentPackIds.length > 0) && (draftGameId !== "dubbing" || draftContentPackIds.length === 1) && (draftGameId !== "jeopardy" || jeopardyRolesReady);
  if (active && room.gameId === "alias") {
    return <main className={me.isBigScreen ? "alias-session-shell is-big-screen big-screen-mode" : "alias-session-shell is-player-view"}>
      <AliasGameRenderer active={active} me={me} isHost={isHost} myTurn={myTurn} busy={busy} secondsRemaining={secondsRemaining} aliasTeamNames={aliasTeamNames} send={send} onReturnToLobby={returnToLobby}/>
      {error && <div className="inline-error">{error}</div>}
    </main>;
  }
  if (active && room.gameId === "whoami") { return <div className={me.isBigScreen ? "whoami-session-shell is-big-screen" : "whoami-session-shell is-player-view"}><WhoAmIGameRenderer active={active as any} me={me} isHost={isHost} busy={busy} send={send} onReturnToLobby={returnToLobby}/>{error && <div className="inline-error">{error}</div>}</div>; }
  if (active && room.gameId === "jeopardy") { return <div className={me.isBigScreen ? "jeopardy-session-shell is-big-screen" : "jeopardy-session-shell is-player-view"}><JeopardyGameRenderer active={active as unknown as JeopardyState} me={me} isHost={me.gameRole === "host"} canReturnToLobby={isHost} busy={busy} locale={locale} send={send} onReturnToLobby={returnToLobby}/>{error && <div className="inline-error">{error}</div>}</div>; }
  if (active && room.gameId === "dubbing") { return <div className={me.isBigScreen ? "dubbing-session-shell is-big-screen" : "dubbing-session-shell is-player-view"}><DubbingGameRenderer active={active as any} me={me} isHost={isHost} busy={busy} send={send} roomCode={room.code} onReturnToLobby={returnToLobby}/>{error && <div className="inline-error">{error}</div>}</div>; }
  if (active && room.gameId === "quiz") {
    return <div className={me.isBigScreen ? "quiz-session-shell is-big-screen" : "quiz-session-shell is-player-view"}>
      <QuizGameRenderer active={{
        ...(active as unknown as QuizState),
        players: (active as unknown as QuizState).players.filter(player => room.members.some(member => member.memberId === player.memberId)),
        scores: Object.fromEntries(Object.entries((active as unknown as QuizState).scores).filter(([memberId]) => room.members.some(member => member.memberId === memberId))),
        currentStreaks: Object.fromEntries(Object.entries((active as unknown as QuizState).currentStreaks ?? {}).filter(([memberId]) => room.members.some(member => member.memberId === memberId))),
        bestStreaks: Object.fromEntries(Object.entries((active as unknown as QuizState).bestStreaks ?? {}).filter(([memberId]) => room.members.some(member => member.memberId === memberId)))
      }} me={me} isHost={isHost} busy={busy} send={send} onReturnToLobby={returnToLobby}/>
      {error && <div className="inline-error">{error}</div>}
    </div>;
  }

  if (room.status === "Waiting") {
  const overlayMounted = sheetMode !== "full" || catalogRender;
  return <>
  <main ref={sheetRef} className="room-wrap lobby-screen lobby-sheet" data-sheet={sheetMode} data-layer={overlayMounted?"over":"base"} style={{"--sheet-top": sheetTop + "px"} as CSSProperties}>
    <div className="sheet-dock" aria-hidden={sheetMode==="full"}>
      <span className="dock-grip" aria-hidden="true"/>
      <div className="dock-bar">
        <div className="room-catalog-strip-room"><strong>{code}</strong><span>КОД КОМНАТЫ</span></div>
        <div className="room-catalog-strip-players"><Users size={17}/><strong>{playerCount}</strong><span>участников</span></div>
        <div className="room-catalog-strip-game"><Gamepad2 size={17}/><span>{selectedActivity?.definition.displayName ?? room.gameId}{currentPackTitles.length>0?" · "+currentPackTitles.join(", "):""}</span></div>
        <button type="button" className="button primary" onClick={closeCatalog}>Вернуться в комнату <ArrowRight size={16}/></button>
      </div>
      <div className="dock-peek">
        {previewPack && <div className="pack-peek">
          <PackInfo pack={previewPack} gameName={previewGame?.definition.displayName}/>
          <div className="pack-peek-actions">
            <button type="button" className="button primary" disabled={!previewGame} onClick={()=>previewGame&&applyPack(previewPack,previewGame)}><Check size={16}/> Выбрать этот пак</button>
            <button type="button" className="button secondary" onClick={()=>setSheetMode("docked")}>Отмена</button>
            <small>Нажми на пак ещё раз — и он применится сразу</small>
          </div>
        </div>}
      </div>
    </div>
    <div className="lobby-topbar">
      <div className="lobby-topbar-spacer"/>{isHost && <button className={me.isBigScreen ? "bigscreen-toggle active" : "bigscreen-toggle"} onClick={toggleDisplayMode}><MonitorPlay size={17}/><span>BigScreen</span><i/><small>{me.isBigScreen ? "Общий экран · не занимает место игрока" : "Ты участвуешь как игрок"}</small></button>}
      <div className="room-head-actions"><button className="button secondary" disabled={busy} onClick={() => { if (!leaveArmed) { setLeaveArmed(true); window.setTimeout(() => setLeaveArmed(false), 3500); return; } void leaveRoom(); }}>{leaveArmed ? "Подтвердить" : isHost ? "Закрыть комнату" : "Выйти из комнаты"}</button></div>
    </div>
    <div className="room-lobby-layout">
      <section className="room-lobby-panel room-lobby-activity">
        <div className="activity-card-heading"><div className="eyebrow">ТЕКУЩИЙ РЕЖИМ</div><span className="activity-live-dot"/> <small>ГОТОВ К ИГРЕ</small></div>
        <div className="activity-cover activity-preview-trigger" aria-hidden="true">
          {selectedActivity?.definition.gameId==="quiz"?<Brain size={42}/>:<Gamepad2 size={42}/>}<span className="activity-cover-mark">{selectedActivity?.definition.displayName ?? "OKPARTY"}</span>
        </div>
        {isHost && <button type="button" className="activity-change-pill" onClick={openCatalog}><Search size={14}/> Изменить игру или пак <ArrowRight size={14}/></button>}
        <div className="activity-card-copy">
          <h2>{selectedActivity?.definition.displayName ?? room.gameId}</h2>
          <p>{selectedActivity?.definition.description ?? "Игровой режим OkParty"}</p>
          <div className="activity-facts"><span>{room.minimumPlayers}–{room.maximumPlayers} игроков</span><span>Правила игры</span></div>
          {currentPackTitles.length > 0 && <div className="activity-selected-packs"><small>ВЫБРАННЫЕ ПАКИ</small>{room.contentPacks?.map(pack=>{const item=availablePacks.find(value=>value.id===pack.contentId);return <div className="activity-selected-pack-row" key={pack.contentId}>{pack.previewImage ? <img className="activity-selected-pack-preview" src={pack.previewImage} alt="" loading="lazy"/> : null}<span>{pack.title}</span>{account?.authenticated && item && !ownedPackIds.includes(item.id) && <button type="button" onClick={()=>{setReportingPack(item);setReportReason("inappropriate");setReportDetails("");}}><Flag size={12}/> Пожаловаться</button>}</div>;})}</div>}
        </div>
        {isHost && (draftGameId === "alias" || draftGameId === "quiz" || draftGameId === "jeopardy" || draftGameId === "dubbing") && <div className="activity-card-actions">
          <button className="button secondary lobby-open-settings" onClick={()=>setSettingsOpen(true)}><SlidersHorizontal size={17}/> Настройки игры</button>
        </div>}
      </section>

      <section className="room-lobby-panel room-lobby-players">
        <div className="players-title"><div><div className="eyebrow">УЧАСТНИКИ КОМНАТЫ</div><h3>Игроки <button type="button" className="room-capacity-trigger" onClick={() => setUpgradePromptOpen(true)} aria-label="Лимит игроков и тариф">{playerCount} / {effectivePlayerLimit}</button></h3></div></div>
        <div className="players-list">{room.members.filter(member=>!member.isBigScreen).map((member,index) => <div className="player player-managed" key={member.memberId}>
          <div className={`player-avatar avatar-${index % 5}`}>{member.displayName.slice(0,1).toUpperCase()}</div>
          <div className="player-name"><strong>{member.displayName} {member.memberId === me.memberId && <small>ТЫ</small>}</strong><span>{member.isBigScreen ? "Big Screen" : member.role === "Host" ? "Организатор" : "Игрок"}{member.teamId != null ? ` · ${teamNames[Number(member.teamId)] ?? "Команда"}` : ""}</span></div>
          {room.gameId === "jeopardy" && !member.isBigScreen && <div className="member-game-roles" role="group" aria-label={`Игровая роль ${member.displayName}`}>
            <label><input type="checkbox" checked={member.gameRole === "host"} disabled={busy || (member.memberId !== me.memberId && !isHost)} onChange={e=>void setGameRole(member.memberId,e.target.checked?"host":null)}/>Ведущий</label>
            <label><input type="checkbox" checked={member.gameRole === "contestant"} disabled={busy || (member.memberId !== me.memberId && !isHost)} onChange={e=>void setGameRole(member.memberId,e.target.checked?"contestant":null)}/>Игрок</label>
          </div>}
          {member.role === "Host" && <Crown size={16} className="crown"/>}
          {room.gameId === "alias" && !member.isBigScreen && (isHost || member.memberId === me.memberId) && <div className="member-actions">
            <button type="button" className="member-team-picker-trigger" aria-expanded={teamPickerOpen === member.memberId} aria-label={`Выбрать команду для ${member.displayName}`} disabled={busy} onClick={()=>setTeamPickerOpen(current=>current===member.memberId?null:member.memberId)}>
              {member.teamId == null ? "Назначить команду" : teamNames[Number(member.teamId)] ?? "Команда"} <ChevronDown size={14}/>
            </button>
            {teamPickerOpen === member.memberId && <div className="member-team-picker" role="group" aria-label={`Команды для ${member.displayName}`}>
              {teamNames.slice(0,teamCount).map((name,index)=><button type="button" key={index} className={member.teamId===String(index)?"selected":""} disabled={busy} onClick={()=>void assignTeam(member.memberId,String(index))}>{name}</button>)}
              <button type="button" className="unassign" disabled={busy || member.teamId==null} onClick={()=>void assignTeam(member.memberId,"")}>Без команды</button>
            </div>}
            <span className={`connection-dot ${member.isConnected ? "online" : ""}`}/>
            {isHost && member.memberId !== me.memberId && <button className="member-kick" title="Удалить игрока" aria-label={`Удалить игрока ${member.displayName}`} disabled={busy} onClick={()=>void kickMember(member.memberId)}><X size={14}/></button>}
          </div>}
          {!(room.gameId === "alias" && !member.isBigScreen && (isHost || member.memberId === me.memberId)) && <span className={`connection-dot ${member.isConnected ? "online" : ""}`}/>}
          {isHost && member.memberId !== me.memberId && room.gameId !== "alias" && <button className="member-kick" title="Удалить игрока" disabled={busy} onClick={()=>void kickMember(member.memberId)}><X size={14}/></button>}
        </div>)}</div>
        <span className="minimum-note">{playerCount} / {room.minimumPlayers} игроков для старта{playerCount < room.minimumPlayers ? " · нужно ещё " + (room.minimumPlayers-playerCount) : ""}{room.gameId === "alias" && !teamsReady ? " · всем игрокам нужно выбрать команду, в каждой команде должен быть участник" : (room.gameId === "quiz" || room.gameId === "jeopardy" || room.gameId === "dubbing") && draftContentPackIds.length === 0 ? " · выбери хотя бы один пак контента" : ""}</span>
      </section>


      <section className="room-lobby-panel room-lobby-general">
        <button className={`room-lobby-code${roomCodeCopied ? " copied" : ""}`} onClick={copyRoomCode} aria-label="Скопировать код комнаты" title="Код комнаты">
          {code}
          <span className={`copy-feedback${roomCodeCopied ? " visible" : ""}`}><Check size={14}/>{roomCodeCopied ? "Код скопирован" : "Скопировать код"}</span>
        </button>
        <div className="lobby-invite-qr">
          <button className={`room-lobby-qr${inviteCopied ? " copied" : ""}`} onClick={copy} aria-label="Скопировать ссылку подключения" title="QR-код приглашения">
            <QRCodeSVG value={window.location.origin + "/join/" + code} size={260} level="M" bgColor="#ffffff" fgColor="#000000" includeMargin/>
            <span className={`copy-feedback${inviteCopied ? " visible" : ""}`}>{inviteCopied ? "Ссылка скопирована" : "Скопировать ссылку"}</span>
          </button>
        </div>
      </section>

      <div className="room-lobby-launch">{isHost && <button className="button primary" disabled={busy || !launchRequirementsMet} onClick={start}>{busy ? <LoaderCircle className="spin" size={17}/> : <><Sparkles size={17}/> Запустить игру</>}</button>}</div>
    </div>
      {settingsRender && <div className="lobby-settings-backdrop" data-state={settingsOpen?"open":"closed"} role="presentation" onMouseDown={e=>{if(e.target===e.currentTarget)setSettingsOpen(false);}}>
        <section className="lobby-settings-modal" role="dialog" aria-modal="true" aria-labelledby="lobby-settings-title">
          <header><div><span className="eyebrow">УПРАВЛЕНИЕ КОМНАТОЙ</span><h2 id="lobby-settings-title">Настройки {selectedActivity?.definition.displayName ?? "игры"}</h2></div><button className="icon-button" onClick={()=>setSettingsOpen(false)} aria-label="Закрыть настройки"><X size={22}/></button></header>
          <div className="lobby-settings-modal-content">
            {draftGameId==="quiz" && (()=>{
              const q=draftQuizSettings;
              const setQ=(key:keyof typeof q,value:number|boolean)=>{setDraftQuizSettings(v=>({...v,[key]:value}));draftsDirty.current=true;};
              const num=(key:keyof typeof q)=>(e:ChangeEvent<HTMLInputElement>)=>setQ(key,Number(e.target.value));
              return <div className="qs">
                <div className="qs-col">
                  <section className="qs-card">
                    <div className="qs-title">Основное</div>
                    <div className="qs-fields">
                      <label className="qs-field"><span>Время на вопрос</span><div className="qs-input"><input type="number" min={10} max={180} step={5} value={q.questionTimeSeconds} onChange={num("questionTimeSeconds")}/><em>сек</em></div></label>
                      <label className="qs-field"><span>Очки за ответ</span><div className="qs-input"><input type="number" min={100} max={10000} step={100} value={q.pointsPerQuestion} onChange={num("pointsPerQuestion")}/><em>очков</em></div></label>
                    </div>
                    <label className="qs-row"><span className="qs-text"><strong>Перемешивать вопросы</strong><small>Порядок вопросов будет случайным в каждой игре.</small></span><input type="checkbox" className="qs-switch" checked={q.shuffleQuestions} onChange={e=>setQ("shuffleQuestions",e.target.checked)}/></label>
                  </section>
                  <section className="qs-card">
                    <div className="qs-title">Следующий вопрос</div>
                    <label className="qs-row"><span className="qs-text"><strong>Переход вручную</strong><small>Хост сам решает, когда показать следующий вопрос.</small></span><input type="checkbox" className="qs-switch" checked={q.hostConfirmsNextQuestion} onChange={e=>setQ("hostConfirmsNextQuestion",e.target.checked)}/></label>
                    {!q.hostConfirmsNextQuestion && <div className="qs-fields"><label className="qs-field"><span>Автопереход через</span><div className="qs-input"><input type="number" min={1} max={30} value={q.nextQuestionDelaySeconds} onChange={num("nextQuestionDelaySeconds")}/><em>сек</em></div></label></div>}
                  </section>
                </div>
                <div className="qs-col">
                  <section className="qs-card">
                    <div className="qs-title">Бонусы</div>
                    <label className="qs-row"><span className="qs-text"><strong>За скорость ответа</strong><small>Чем быстрее ответ, тем больше очков.</small></span><input type="checkbox" className="qs-switch" checked={q.speedBonusEnabled} onChange={e=>setQ("speedBonusEnabled",e.target.checked)}/></label>
                    {q.speedBonusEnabled && <div className="qs-fields"><label className="qs-field"><span>Максимальный бонус</span><div className="qs-input"><input type="number" min={0} max={5000} step={50} value={q.speedBonusMaxPoints} onChange={num("speedBonusMaxPoints")}/><em>очков</em></div></label></div>}
                    <div className="qs-divider"/>
                    <label className="qs-row"><span className="qs-text"><strong>За серию правильных ответов</strong><small>Награда за ответы подряд без ошибок.</small></span><input type="checkbox" className="qs-switch" checked={q.streakBonusEnabled} onChange={e=>setQ("streakBonusEnabled",e.target.checked)}/></label>
                    {q.streakBonusEnabled && <div className="qs-fields"><label className="qs-field"><span>Каждые</span><div className="qs-input"><input type="number" min={2} max={10} value={q.streakBonusEvery} onChange={num("streakBonusEvery")}/><em>ответов</em></div></label><label className="qs-field"><span>Бонус</span><div className="qs-input"><input type="number" min={0} max={5000} step={50} value={q.streakBonusPoints} onChange={num("streakBonusPoints")}/><em>очков</em></div></label></div>}
                  </section>
                </div>
              </div>;
            })()}
            {draftGameId==="jeopardy" && <div className="qs">
              <div className="qs-col"><section className="qs-card"><div className="qs-title">Тайминги</div>
                <div className="qs-fields">
                  <label className="qs-field"><span>Время на выбор вопроса</span><div className="qs-input"><input type="number" min={5} max={60} value={draftJeopardySettings.questionSelectionSeconds} onChange={e=>{setDraftJeopardySettings(v=>({...v,questionSelectionSeconds:Number(e.target.value)}));draftsDirty.current=true;}}/><em>сек</em></div></label>
                  <label className="qs-field"><span>Окно для нажатия</span><div className="qs-input"><input type="number" min={3} max={30} value={draftJeopardySettings.buzzWindowSeconds} onChange={e=>{setDraftJeopardySettings(v=>({...v,buzzWindowSeconds:Number(e.target.value)}));draftsDirty.current=true;}}/><em>сек</em></div></label>
                  <label className="qs-field"><span>Время на ответ</span><div className="qs-input"><input type="number" min={5} max={180} value={draftJeopardySettings.answerWindowSeconds} onChange={e=>{setDraftJeopardySettings(v=>({...v,answerWindowSeconds:Number(e.target.value)}));draftsDirty.current=true;}}/><em>сек</em></div></label>
                  <label className="qs-field"><span>Показ правильного ответа</span><div className="qs-input"><input type="number" min={0} max={30} value={draftJeopardySettings.answerRevealSeconds} onChange={e=>{setDraftJeopardySettings(v=>({...v,answerRevealSeconds:Number(e.target.value)}));draftsDirty.current=true;}}/><em>сек · 0 — вручную</em></div></label>
                </div>
                <label className="qs-row"><span className="qs-text"><strong>Разрешить фальстарты</strong><small>Раннее нажатие до открытия кнопки лишает игрока попытки на этот вопрос.</small></span><input type="checkbox" className="qs-switch" checked={draftJeopardySettings.allowFalseStarts} onChange={e=>{setDraftJeopardySettings(v=>({...v,allowFalseStarts:e.target.checked}));draftsDirty.current=true;}}/></label>
              </section></div>
              <div className="qs-col"><section className="qs-card"><div className="qs-title">Начисление очков</div>
                <label className="qs-row"><span className="qs-text"><strong>Штраф за неправильный ответ</strong><small>С игрока снимается стоимость выбранного вопроса.</small></span><input type="checkbox" className="qs-switch" checked={draftJeopardySettings.wrongAnswerPenalty} onChange={e=>{setDraftJeopardySettings(v=>({...v,wrongAnswerPenalty:e.target.checked}));draftsDirty.current=true;}}/></label>
              </section></div>
            </div>}
            {draftGameId==="dubbing" && <div className="qs">
              <div className="qs-col dubbing-format-settings"><section className="qs-card"><div className="qs-title">Формат озвучки</div>
                <label className="qs-field dubbing-format-select"><span>Распределение реплик</span><select value={draftDubbingSettings.participationMode} onChange={e=>{setDraftDubbingSettings(v=>({...v,participationMode:e.target.value,performanceMode:e.target.value==="by-line"?"parallel":v.performanceMode}));draftsDirty.current=true;}}><option value="by-line">По репликам · каждый выбирает любую свободную</option><option value="by-role">По ролям · участники выбирают персонажей</option></select></label>
                {draftDubbingSettings.participationMode==="by-role"&&<label className="qs-field dubbing-format-select"><span>Порядок озвучки</span><select value={draftDubbingSettings.performanceMode} onChange={e=>{setDraftDubbingSettings(v=>({...v,performanceMode:e.target.value}));draftsDirty.current=true;}}><option value="parallel">Параллельно</option><option value="sequential">По очереди</option></select></label>}
              </section></div>

            </div>}
            {draftGameId==="alias" && (()=>{
              const s=draftSettings;
              const teamKeys=["teamOneName","teamTwoName","teamThreeName","teamFourName","teamFiveName","teamSixName","teamSevenName","teamEightName"] as (keyof AliasSettings)[];
              const setS=(key:keyof AliasSettings,value:number|string|boolean)=>{setDraftSettings(v=>({...v,[key]:value}));draftsDirty.current=true;};
              const num=(key:keyof AliasSettings)=>(e:ChangeEvent<HTMLInputElement>)=>setS(key,Number(e.target.value));
              return <div className="qs">
                <div className="qs-col">
                  <section className="qs-card">
                    <div className="qs-title">Раунд</div>
                    <div className="qs-fields">
                      <label className="qs-field"><span>Время раунда</span><div className="qs-input"><input type="number" min={30} max={180} step={15} value={s.roundDurationSeconds} onChange={num("roundDurationSeconds")}/><em>сек</em></div></label>
                      <label className="qs-field"><span>Цель игры</span><div className="qs-input"><input type="number" min={5} max={200} value={s.targetScore} onChange={num("targetScore")}/><em>очков</em></div></label>
                    </div>
                  </section>
                  <section className="qs-card">
                    <div className="qs-title">Правила</div>
                    <label className="qs-row"><span className="qs-text"><strong>Доиграть последнее слово</strong><small>Когда время хода вышло, игрок может закончить текущее слово.</small></span><input type="checkbox" className="qs-switch" checked={s.completeLastWordAfterTimeout} onChange={e=>setS("completeLastWordAfterTimeout",e.target.checked)}/></label>
                    <div className="qs-divider"/>
                    <label className="qs-row"><span className="qs-text"><strong>Штраф за пропуск</strong><small>За каждое пропущенное слово команда теряет одно очко.</small></span><input type="checkbox" className="qs-switch" checked={s.skipPenalty} onChange={e=>setS("skipPenalty",e.target.checked)}/></label>
                  </section>
                </div>
                <div className="qs-col">
                  <section className="qs-card">
                    <div className="qs-head"><div className="qs-title">Команды <span className="qs-count">{teamCount} / 8</span></div>{teamCount<8 && <button type="button" className="qs-add" disabled={busy} onClick={()=>{setDraftSettings(v=>({...v,teamCount:teamCount+1,[teamKeys[teamCount]]:`Команда ${teamCount+1}`}));draftsDirty.current=true;}}><Plus size={14}/> Добавить</button>}</div>
                    <div className="qs-teams">{teamNames.slice(0,teamCount).map((teamName,index)=><div className="qs-team" key={index}>
                      <i className="qs-team-dot" data-i={index}>{index+1}</i>
                      <input aria-label={`Название команды ${index+1}`} placeholder={`Название ${index+1}`} value={teamName} onChange={e=>setS(teamKeys[index],e.target.value)}/>
                      {teamCount>2 && <button type="button" className="qs-icon-btn" title={"Удалить "+teamName} aria-label={"Удалить "+teamName} disabled={busy} onClick={()=>void removeTeam(index)}><X size={15}/></button>}
                    </div>)}</div>
                  </section>
                </div>
              </div>;
            })()}
          </div>
          <footer><span>{busy?"Сохраняем изменения…":"Изменения сохраняются автоматически"}</span><button className="button primary" onClick={()=>setSettingsOpen(false)}>Готово</button></footer>
        </section>
      </div>}
    {error && <div className="inline-error"><X size={15}/>{error}</div>}
  </main>
    {overlayMounted && <section className="room-catalog-overlay" data-sheet={sheetMode} data-state={sheetMode==="full"?"closing":"open"} aria-label="Каталог игр и паков">
      <header className="room-catalog-header">
        <div><span className="eyebrow">OKPARTY · КАТАЛОГ</span><h1>Во что сыграем?</h1><p>Нажми на пак — увидишь детали, нажми ещё раз — выберешь. Комната и участники останутся на месте.</p></div>
        <button className="icon-button" onClick={closeCatalog} aria-label="Вернуться в комнату"><X size={22}/></button>
      </header>
      <div className="room-catalog-toolbar">
        <label className="room-catalog-search"><Search size={18}/><input value={catalogQuery} onChange={e=>setCatalogQuery(e.target.value)} placeholder="Найти игру или пак…"/></label>
        <button type="button" className="room-catalog-sort-button" onClick={()=>setCatalogSort(current=>current==="popular"?"name":current==="name"?"newest":"popular")}><Filter size={16}/><span>{catalogSort==="popular"?"По умолчанию":catalogSort==="name"?"По названию":"Сначала новые"}</span><ChevronDown size={14}/></button>
      </div>
      <div className="room-catalog-mode-chips" aria-label="Фильтр по игровому режиму">
        {sortedCatalogGames.map(game=><button type="button" key={game.definition.gameId} className={catalogGameFilter===game.definition.gameId?"active":""} onClick={()=>{setCatalogGameFilter(current=>current===game.definition.gameId?"all":game.definition.gameId);chooseActivity(game);}}>
          {game.definition.gameId==="quiz"?<Brain size={15}/>:game.definition.gameId==="alias"?<Clapperboard size={15}/>:<Gamepad2 size={15}/>}<span>{game.definition.displayName}</span>
        </button>)}
      </div>
      <section className="room-catalog-section"><div className="room-catalog-section-title"><div><span className="eyebrow">{catalogGameFilter==="all"?"ТВОЙ ВЫБОР":selectedActivity?.definition.displayName.toUpperCase()}</span><h2>Паки и наборы</h2></div><small>{sortedCatalogPacks.length} доступно</small></div><div className="room-catalog-grid pack-grid">
        {sortedCatalogPacks.map(pack=>{const compatibleGame=games.find(game=>game.definition.supportedContentTypeIds?.includes(pack.contentTypeId));const selected=draftContentPackIds.includes(pack.id)&&draftGameId===compatibleGame?.definition.gameId;const previewing=sheetMode==="peek"&&previewPackId===pack.id;return <div className="room-catalog-pack-row" key={pack.id}><button type="button" className={"room-catalog-card room-catalog-pack"+(selected?" selected":"")+(previewing?" previewing":"")} onClick={()=>{if(!compatibleGame||sheetMode==="full")return;if(previewing)applyPack(pack,compatibleGame);else{setPreviewPackId(pack.id);setSheetMode("peek");}}} onDoubleClick={e=>{e.preventDefault();e.stopPropagation();}}>
          <span className="room-catalog-art pack-art"><FileText size={24}/></span><span className="room-catalog-card-copy"><strong>{pack.title}</strong><small>{pack.description || "Пользовательский набор контента"}</small><em>{pack.visibility==="public"?"Опубликованный пак":"Доступный пак"} · v{pack.currentVersion}</em></span><span className="room-catalog-card-action">{previewing?"Нажми ещё раз":selected?"Выбрано":"Подробнее"} <ArrowRight size={15}/></span>
        </button>{account?.authenticated && !ownedPackIds.includes(pack.id) && (pack.visibility==="public" || pack.visibility==="unlisted") && <button type="button" className="room-catalog-report" onClick={()=>{setReportingPack(pack);setReportReason("inappropriate");setReportDetails("");}}><Flag size={14}/> Пожаловаться</button>}</div>;})}
        {!sortedCatalogPacks.length && <p className="room-catalog-empty">Паки не найдены. Попробуй другой фильтр или запрос.</p>}
      </div></section>
    </section>}
    {reportingPack && <div className="room-catalog-report-backdrop" role="presentation" onMouseDown={e=>{if(e.target===e.currentTarget&&!reportBusy)setReportingPack(null);}}>
      <section className="room-catalog-report-dialog" role="dialog" aria-modal="true" aria-labelledby="room-report-title">
        <header><div><span className="eyebrow">ОБРАТНАЯ СВЯЗЬ</span><h2 id="room-report-title">Пожаловаться на пак</h2><p>{reportingPack.title}</p></div><button className="icon-button" disabled={reportBusy} onClick={()=>setReportingPack(null)} aria-label="Закрыть"><X size={20}/></button></header>
        <label className="field"><span>ПРИЧИНА</span><select value={reportReason} onChange={e=>setReportReason(e.target.value)}><option value="inappropriate">Неприемлемый контент</option><option value="copyright">Нарушение авторских прав</option><option value="spam">Спам</option><option value="harassment">Травля или оскорбления</option><option value="other">Другое</option></select></label>
        <label className="field"><span>ПОДРОБНОСТИ · НЕОБЯЗАТЕЛЬНО</span><textarea rows={3} maxLength={1000} value={reportDetails} onChange={e=>setReportDetails(e.target.value)} placeholder="Расскажи, что не так…"/></label>
        <footer><button className="button secondary" disabled={reportBusy} onClick={()=>setReportingPack(null)}>Отмена</button><button className="button primary" disabled={reportBusy} onClick={()=>void submitContentReport()}>{reportBusy?<LoaderCircle className="spin" size={16}/>:<Flag size={15}/>} Отправить жалобу</button></footer>
      </section>
    </div>}
  </>;
  }

  return <main className={me.isBigScreen ? "room-wrap big-screen-mode" : "room-wrap"}>
    <button className="back-link" onClick={onBack}><ArrowLeft size={16}/> На главную</button>
    <div className="room-head"><div><div className="eyebrow"><span className="eyebrow-dot"/> {room.status === "InGame" ? "ИГРА ИДЁТ" : "КОМНАТА ОЖИДАЕТ"}</div><h1>Комната <em>{code}</em></h1><p>{room.gameId.toUpperCase()} · {room.minimumPlayers}–{room.maximumPlayers} игроков</p></div><div className="room-head-actions"><button className="button secondary" onClick={copy}>{inviteCopied ? <Check size={16}/> : <Copy size={16}/>} {inviteCopied ? "Ссылка скопирована" : "Пригласить"}</button></div></div>
    <div className={active ? "room-grid game-session-grid" : "room-grid"}><section className="room-main">
      {active && room.gameId === "alias" ? <AliasGameRenderer active={active} me={me} isHost={isHost} myTurn={myTurn} busy={busy} secondsRemaining={secondsRemaining} aliasTeamNames={aliasTeamNames} send={send} onReturnToLobby={returnToLobby}/>  : active ? <div className="waiting-card"><div className="waiting-icon"><Gamepad2 size={25}/></div><div className="eyebrow">АКТИВНОСТЬ ЗАПУЩЕНА</div><h2>{selectedActivity?.definition.displayName ?? room.gameId}</h2><p>Для этой активности ещё не подключён экранный интерфейс в клиенте. Игровая сессия и комната остаются доступны.</p></div> : <div className="waiting-card"><div className="waiting-icon"><Users size={25}/></div><div className="eyebrow">КОМНАТА СОЗДАНА</div><h2>Ждём остальных</h2><p>Отправь друзьям код комнаты. Как только все соберутся, можно начинать.</p><div className="room-code-big">{code}</div><div className="room-invite-qr"><QRCodeSVG value={window.location.origin + "/join/" + code} size={184} level="M" bgColor="#ffffff" fgColor="#11110f" includeMargin/><span>СКАНИРУЙ КАМЕРОЙ ТЕЛЕФОНА</span></div><button className="button secondary wide" onClick={copy}><Link2 size={16}/> Скопировать ссылку-приглашение</button>{isHost && <button className="button primary wide" disabled={busy || (playerCount) < room.minimumPlayers} onClick={start}>{busy ? <LoaderCircle className="spin" size={17}/> : <><Sparkles size={17}/> Запустить игру</>}</button>}<span className="minimum-note">{playerCount} / {room.minimumPlayers} игроков для старта{playerCount < teamCount ? ` · для ${teamCount} команд нужно минимум ${teamCount} игрока` : ""}</span></div>}
      {error && <div className="inline-error"><X size={15}/>{error}</div>}
    </section>{!active && <aside className="players-card"><div className="players-title"><div><div className="eyebrow">УЧАСТНИКИ</div><h3>Свои люди <span>{room.members.length}</span></h3></div></div>
      {isHost && room.status === "Waiting" && <section className="lobby-settings"><div className="eyebrow">УПРАВЛЕНИЕ ЛОББИ</div><h3>Настройки комнаты</h3>
        <div className="activity-editor">
          <label className="field"><span>АКТИВНОСТЬ</span><select value={draftGameId} disabled={busy} onChange={e => { const next = games.find(game => game.definition.gameId === e.target.value); setDraftGameId(e.target.value);  setDraftContentPackIds([]); if (next) { setDraftHostParticipates(Boolean(next.definition.capabilities & 8)); if (next.definition.gameId === "quiz") { const defaults = next.defaultSettings ?? {}; setDraftQuizSettings({ questionTimeSeconds: Number(defaults.questionTimeSeconds ?? 20), pointsPerQuestion: Number(defaults.pointsPerQuestion ?? 1000), shuffleQuestions: Boolean(defaults.shuffleQuestions ?? true), speedBonusEnabled: Boolean(defaults.speedBonusEnabled ?? true), speedBonusMaxPoints: Number(defaults.speedBonusMaxPoints ?? 500), streakBonusEnabled: Boolean(defaults.streakBonusEnabled ?? true), streakBonusEvery: Number(defaults.streakBonusEvery ?? 3), streakBonusPoints: Number(defaults.streakBonusPoints ?? 250), hostConfirmsNextQuestion: Boolean(defaults.hostConfirmsNextQuestion ?? true), nextQuestionDelaySeconds: Number(defaults.nextQuestionDelaySeconds ?? 5) }); } if (next.definition.gameId === "whoami") { const defaults = next.defaultSettings ?? {}; setDraftWhoAmISettings({ limitAttempts: Boolean(defaults.limitAttempts ?? true), maxAttempts: Number(defaults.maxAttempts ?? 5) }); } } }}>{
            games.map(game => <option key={game.definition.gameId} value={game.definition.gameId}>{game.definition.displayName}</option>)
          }</select></label>
          {compatiblePacks.length > 0 && <div className="activity-pack-options"><span>{draftGameId === "dubbing" ? "СЦЕНА" : "ПАКИ КОНТЕНТА"}</span>{compatiblePacks.map(pack => <label key={pack.id}><input type="checkbox" checked={draftContentPackIds.includes(pack.id)} onChange={e => setDraftContentPackIds(current => draftGameId === "whoami" || draftGameId === "jeopardy" || draftGameId === "dubbing" ? (e.target.checked ? [pack.id] : []) : e.target.checked ? [...current, pack.id] : current.filter(id => id !== pack.id))}/>{pack.title}</label>)}</div>}
          {selectedActivity?.definition.supportedContentTypeIds?.length && !compatiblePacks.length && <small className="lobby-help">Нет доступных паков этого типа в аккаунте владельца.</small>}
          <button className="button secondary wide" disabled={busy || !selectedActivity} onClick={() => void saveActivity()}>{busy ? <LoaderCircle className="spin" size={15}/> : <Check size={15}/>} Применить активность</button>
        </div>
        {room.gameId === "whoami" && <><h3>Правила WhoAmI</h3><label className="display-mode-choice alias-rule-toggle"><input type="checkbox" checked={draftWhoAmISettings.limitAttempts} onChange={e => { setDraftWhoAmISettings(value => ({ ...value, limitAttempts: e.target.checked })); draftsDirty.current = true; }}/><span><strong>Лимит попыток</strong><small>После последней неверной догадки игрок проигрывает.</small></span></label>{draftWhoAmISettings.limitAttempts && <label className="field"><span>ПОПЫТОК НА ИГРОКА</span><input type="number" min={1} max={20} value={draftWhoAmISettings.maxAttempts} onChange={e => { setDraftWhoAmISettings(value => ({ ...value, maxAttempts: Math.max(1, Math.min(20, Number(e.target.value) || 1)) })); draftsDirty.current = true; }}/></label>}</>}
        {room.gameId === "alias" && <><h3>Правила Alias</h3><div className="lobby-settings-grid"><label className="field"><span>ВРЕМЯ ХОДА · СЕК</span><input type="number" min={30} max={180} step={15} value={draftSettings.roundDurationSeconds} onChange={e => setDraftSettings(s => ({ ...s, roundDurationSeconds: Number(e.target.value) }))}/></label><label className="field"><span>ЦЕЛЬ · ОЧКОВ</span><input type="number" min={5} max={200} value={draftSettings.targetScore} onChange={e => setDraftSettings(s => ({ ...s, targetScore: Number(e.target.value) }))}/></label></div><div className="team-name-fields"><div className="team-names-heading">КОМАНДЫ:</div>{teamNames.slice(0,teamCount).map((name,index)=><label className="field team-name-field" key={index}><input aria-label={`Название команды ${index+1}`} placeholder={`Название ${index+1}`} maxLength={24} value={name} onChange={e=>{const key=["teamOneName","teamTwoName","teamThreeName","teamFourName","teamFiveName","teamSixName","teamSevenName","teamEightName"][index] as keyof AliasSettings;setDraftSettings(v=>({...v,[key]:e.target.value}));draftsDirty.current=true;}}/></label>)}</div><label className="display-mode-choice alias-rule-toggle"><input type="checkbox" checked={draftSettings.completeLastWordAfterTimeout} onChange={e=>{setDraftSettings(v=>({...v,completeLastWordAfterTimeout:e.target.checked}));draftsDirty.current=true;}}/><span><strong>Завершать последнее слово после таймера</strong><small>Игрок сможет закончить текущее слово, даже если время хода вышло.</small></span></label><div className="team-edit-actions">{teamCount < 8&&<button className="button secondary" onClick={()=>{const key=["teamOneName","teamTwoName","teamThreeName","teamFourName","teamFiveName","teamSixName","teamSevenName","teamEightName"][teamCount] as keyof AliasSettings;setDraftSettings(v=>({...v,teamCount:teamCount+1,[key]:`Команда ${teamCount+1}`}));draftsDirty.current=true;}}>＋ Добавить команду</button>}{teamCount>2&&<button className="button secondary" onClick={()=>{setDraftSettings(v=>({...v,teamCount:teamCount-1}));draftsDirty.current=true;}}>− Удалить команду</button>}</div></>}</section>}
      <div className="players-list">{room.members.map((member, index) => <div className="player player-managed" key={member.memberId}><div className={`player-avatar avatar-${index % 5}`}>{member.displayName.slice(0,1).toUpperCase()}</div><div className="player-name"><strong>{member.displayName} {member.memberId === me.memberId && <small>ТЫ</small>}</strong><span>{member.isBigScreen ? "Big Screen" : member.role === "Host" ? "Организатор" : "Игрок"}{member.teamId != null ? ` · ${member.teamId === "0" ? (room.settings.teamOneName ?? "Команда 1") : (room.settings.teamTwoName ?? "Команда 2")}` : ""}</span></div>{member.role === "Host" && <Crown size={16} className="crown"/>}<span className={`connection-dot ${member.isConnected ? "online" : ""}`}/>
        {room.gameId === "alias" && !member.isBigScreen && (isHost || member.memberId === me.memberId) && <select className="member-assignment-select" aria-label={`Команда участника ${member.displayName}`} value={member.teamId ?? ""} disabled={busy} onChange={e => void assignTeam(member.memberId,e.target.value)}><option value="">Выбрать команду</option>{teamNames.slice(0,teamCount).map((name,index)=><option key={index} value={String(index)}>{name}</option>)}</select>}{isHost && room.status === "Waiting" && member.role !== "Host" && <button className="member-kick" title="Удалить игрока" disabled={busy} onClick={() => void kickMember(member.memberId)}><X size={14}/></button>}
        
      </div>)}</div><div className="room-info"><div><span>Игра</span><strong>{room.gameId.toUpperCase()}</strong></div><div><span>Твоя роль</span><strong>{me.isBigScreen ? "Big Screen" : me.role === "Host" ? "Организатор" : "Игрок"}</strong></div></div><div className="identity-note"><LockKeyhole size={15}/><span>Ты вернёшься в эту комнату, пока сохраняется cookie на этом устройстве.</span></div></aside>}</div>
      {upgradePromptOpen && <div className="upgrade-modal-backdrop" role="presentation" onMouseDown={event => { if (event.target === event.currentTarget) setUpgradePromptOpen(false); }}>
        <section className="upgrade-modal" role="dialog" aria-modal="true" aria-labelledby="room-upgrade-title">
          <button className="upgrade-modal-close" onClick={() => setUpgradePromptOpen(false)} aria-label="Закрыть"><X size={18}/></button>
          <div className="billing-icon"><Crown size={22}/></div>
          <h2 id="room-upgrade-title">{localStorage.getItem("okparty-locale") === "en" ? "Want a bigger room?" : "Хочешь больше игроков?"}</h2>
          <p>{localStorage.getItem("okparty-locale") === "en"
            ? (planPlayerLimit <= room.maximumPlayers
              ? `Your host plan allows up to ${planPlayerLimit} players. This game supports up to ${room.maximumPlayers}. Upgrade your plan to invite more players, up to the game's maximum.`
              : `Your plan already allows ${planPlayerLimit} players, but this game supports only ${room.maximumPlayers}. Upgrading will not increase the limit for this game.`)
            : (planPlayerLimit <= room.maximumPlayers
              ? `Тариф организатора позволяет пригласить до ${planPlayerLimit} игроков. Игра поддерживает до ${room.maximumPlayers}. Сменить план, чтобы пригласить больше игроков в пределах лимита игры?`
              : `Тариф уже позволяет пригласить ${planPlayerLimit} игроков, но эта игра поддерживает только ${room.maximumPlayers}. Смена тарифа не увеличит лимит этой игры.`)}</p>
          <div className="upgrade-modal-actions">
            <button className="button secondary" onClick={() => setUpgradePromptOpen(false)}>{localStorage.getItem("okparty-locale") === "en" ? "Close" : "Закрыть"}</button>
            {planPlayerLimit <= room.maximumPlayers && <button className="button primary" onClick={() => go("/billing")}>{localStorage.getItem("okparty-locale") === "en" ? "Change plan" : "Сменить план"}</button>}
          </div>
        </section>
      </div>}
  </main>;
}

function SettingsPage({ locale, onLocaleChange, onBack }: { locale: "ru" | "en"; onLocaleChange: (value: "ru" | "en") => void; onBack: () => void }) { return <main className="settings-page"><button className="back-link" onClick={onBack}><ArrowLeft size={16}/> {locale === "ru" ? "На главную" : "Home"}</button><section className="settings-card"><div className="eyebrow">{locale === "ru" ? "ПРЕДПОЧТЕНИЯ" : "PREFERENCES"}</div><h1>{locale === "ru" ? "Настройки" : "Settings"}</h1><label className="field"><span>{locale === "ru" ? "ЯЗЫК ИНТЕРФЕЙСА" : "INTERFACE LANGUAGE"}</span><select value={locale} onChange={event => onLocaleChange(event.target.value as "ru" | "en")}><option value="ru">Русский</option><option value="en">English</option></select></label></section></main>; }
