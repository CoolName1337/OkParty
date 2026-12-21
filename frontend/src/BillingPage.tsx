import { useCallback, useEffect, useState } from "react";
import { ArrowLeft, Check, Crown, FlaskConical, LoaderCircle, LockKeyhole, ShieldCheck, Sparkles, X } from "lucide-react";
import type { Account } from "./ui-models";

type Locale = "ru" | "en";
type PlanCode = "free" | "plus" | "pro" | "holidaypass";
type BillingState = {
  planCode: PlanCode;
  subscriptionStatus: string | null;
  currentPeriodEnd: string | null;
  developmentOverride: boolean;
  developmentOverrideExpiresAt: string | null;
  developmentToolsAvailable: boolean;
  entitlements: Record<string, boolean | number | string>;
};

const copy = {
  ru: {
    back: "На главную", eyebrow: "ТВОЙ АККАУНТ", title: "Больше возможностей. Больше игры.",
    subtitle: "Выбери уровень OkParty для своей компании. Оплата пока не подключена — реальные покупки появятся после подключения платёжного провайдера.",
    current: "ТЕКУЩИЙ ПЛАН", active: "Текущий план", monthly: "/ месяц", oneTime: "· 24 часа",
    freeName: "Free", plusName: "Plus", proName: "Pro", holidayName: "HolidayPass",
    freeDesc: "Для небольших компаний и быстрых игровых вечеров.",
    plusDesc: "Больше друзей, места для медиа и настроек комнаты.",
    proDesc: "Максимум возможностей для больших компаний.",
    holidayDesc: "Возможности Pro на ближайшие 24 часа.",
    details: "Подробнее", currentPlan: "Твой план", unavailable: "Скоро",
    reference: "Ориентировочные цены в USD. Локальные цены появятся после настройки рынков и платёжного провайдера.",
    featuresTitle: "Что входит в план", players: "Игроков в комнате", storage: "Место для медиа",
    upload: "Максимальный размер одного файла", quality: "Качество скачивания медиа",
    standard: "Обычное", high: "Повышенное", original: "Исходный файл",
    qualityStandard: "Обычный уровень доступа к скачиванию.",
    qualityHigh: "Расширенный уровень доступа к скачиванию.",
    qualityOriginal: "Доступ к исходному загруженному файлу.",
    themes: "Фоны и темы комнат", effects: "Дополнительные эффекты", ads: "Отключение рекламы",
    yes: "Включено", no: "Не входит", included: "Входит в план",
    detailsTitle: "Возможности плана", purchase: "Перейти к покупке",
    purchaseSoon: "Покупка пока недоступна", close: "Закрыть",
    devTitle: "Тестирование подписок", devNote: "Только Development-среда. Переключение выдаёт тестовые права твоему аккаунту, не создаёт платёж и недоступно в production.",
    devSelect: "Тестовый план", apply: "Применить для теста", applied: "Тестовый план обновлён.",
    override: "Активен тестовый тариф", expires: "Тестовый доступ действует до", never: "Без срока действия",
    loginTitle: "Войди в аккаунт, чтобы управлять подпиской",
    loginNote: "Тарифы и права привязываются к аккаунту, а не к устройству.",
    signIn: "Войти через Google", loading: "Загружаем Billing…", loadError: "Не удалось загрузить информацию о подписке.",
    noPayment: "Покупки пока отключены", noPaymentNote: "Сейчас реальные платежи не принимаются. Checkout будет включён после подключения и проверки платёжного провайдера.",
    status: "Статус", development: "Development", noSubscription: "Без подписки",
    month: "мес.", hours24: "24 часа", storageNote: "Общий объём файлов во всех твоих паках.", qualityNote: "Это уровень доступа к скачиванию, а не ограничение загрузки. Варианты обработки качества ещё предстоит реализовать."
  },
  en: {
    back: "Home", eyebrow: "YOUR ACCOUNT", title: "More ways to play.",
    subtitle: "Choose the OkParty tier for your group. Payments are not connected yet — real purchases will be enabled after payment-provider onboarding.",
    current: "CURRENT PLAN", active: "Current plan", monthly: "/ month", oneTime: "· 24 hours",
    freeName: "Free", plusName: "Plus", proName: "Pro", holidayName: "HolidayPass",
    freeDesc: "For small groups and casual game nights.",
    plusDesc: "More friends, media storage, and room customization.",
    proDesc: "The full experience for large groups.",
    holidayDesc: "Pro features for the next 24 hours.",
    details: "Details", currentPlan: "Your plan", unavailable: "Coming soon",
    reference: "Reference prices in USD. Local prices will be added after market and payment-provider setup.",
    featuresTitle: "What's included", players: "Players per room", storage: "Media storage",
    upload: "Maximum single-file upload", quality: "Media download quality",
    standard: "Standard", high: "Enhanced", original: "Original file",
    qualityStandard: "Standard download access level.",
    qualityHigh: "Enhanced download access level.",
    qualityOriginal: "Access to the originally uploaded file.",
    themes: "Room backgrounds and themes", effects: "Extra player effects", ads: "Ad removal",
    yes: "Included", no: "Not included", included: "Included in this plan",
    detailsTitle: "Plan details", purchase: "Continue to purchase",
    purchaseSoon: "Purchases are not available yet", close: "Close",
    devTitle: "Subscription testing", devNote: "Development only. Switching grants test entitlements to your account, does not create a payment, and is unavailable in production.",
    devSelect: "Test plan", apply: "Apply test plan", applied: "Test plan updated.",
    override: "Development override active", expires: "Test access expires", never: "No expiry",
    loginTitle: "Sign in to manage your subscription",
    loginNote: "Plans and entitlements belong to your account, not to a device.",
    signIn: "Continue with Google", loading: "Loading Billing…", loadError: "Couldn't load subscription information.",
    noPayment: "Purchases are not available yet", noPaymentNote: "Real payments are not accepted today. Checkout will be enabled after payment-provider onboarding and verification.",
    status: "Status", development: "Development", noSubscription: "No subscription",
    month: "mo.", hours24: "24 hours", storageNote: "Shared file storage across all your packs.", qualityNote: "This is a download access tier, not an upload limit. Actual quality processing still needs to be implemented."
  }
} as const;

const plans: { code: PlanCode; price: string; featured?: boolean }[] = [
  { code: "free", price: "$0" },
  { code: "holidaypass", price: "$1" },
  { code: "plus", price: "$4.99", featured: true },
  { code: "pro", price: "$9.99" }
];

function formatBytes(value: number) {
  if (value >= 1024 ** 3) return `${(value / 1024 ** 3).toFixed(value % (1024 ** 3) === 0 ? 0 : 1)} GB`;
  return `${Math.round(value / 1024 ** 2)} MB`;
}

export default function BillingPage({ locale, account, onBack }: { locale: Locale; account: Account | null; onBack: () => void }) {
  const t = copy[locale];
  const [billing, setBilling] = useState<BillingState | null>(null);
  const [selected, setSelected] = useState<PlanCode>("plus");
  const [detailsPlan, setDetailsPlan] = useState<PlanCode | null>(null);
  const [purchaseNotice, setPurchaseNotice] = useState(false);
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");

  const load = useCallback(async () => {
    setLoading(true);
    setError("");
    try {
      const response = await fetch("/api/v1/account/billing", { credentials: "include" });
      if (!response.ok) throw new Error(response.status === 401 ? "unauthorized" : t.loadError);
      const data = await response.json() as BillingState;
      setBilling(data);
      setSelected(data.planCode);
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : t.loadError);
    } finally {
      setLoading(false);
    }
  }, [t.loadError]);

  useEffect(() => { if (account) void load(); else setLoading(false); }, [account, load]);

  const applyTestPlan = async () => {
    if (!billing?.developmentToolsAvailable || !account) return;
    setSaving(true);
    setError("");
    setNotice("");
    try {
      const response = await fetch("/api/v1/dev/billing/plan", {
        method: "POST",
        credentials: "include",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ planCode: selected })
      });
      if (!response.ok) {
        const body = await response.json().catch(() => ({}));
        throw new Error(body.error ?? t.loadError);
      }
      await load();
      setNotice(t.applied);
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : t.loadError);
    } finally {
      setSaving(false);
    }
  };

  const e = billing?.entitlements ?? {};
  const players = Number(e["room.max_players"] ?? 6);
  const storage = Number(e["media.storage_bytes"] ?? 125829120);
  const upload = Number(e["media.max_upload_bytes"] ?? 10485760);
  const quality = String(e["media.download.quality"] ?? "standard");
  const active = billing?.planCode ?? "free";
  const planName = active === "holidaypass" ? t.holidayName : active === "pro" ? t.proName : active === "plus" ? t.plusName : t.freeName;
  const statusLabel = billing?.subscriptionStatus === "development_override" ? t.development : billing?.subscriptionStatus ?? t.noSubscription;
  const qualityLabel = quality === "original" ? t.original : quality === "high" ? t.high : t.standard;
  const qualityDescription = quality === "original" ? t.qualityOriginal : quality === "high" ? t.qualityHigh : t.qualityStandard;
  const featureRows: Record<PlanCode, string[]> = {
    free: [`6 · ${t.players}`, `120 MB · ${t.storage}`, `10 MB · ${t.upload}`, `${t.quality}: ${t.standard}`, `${t.ads}: ${t.no}`],
    holidaypass: [t.proName, t.hours24, `20 GB · ${t.storage}`, `${t.ads}: ${t.yes}`],
    plus: [`16 · ${t.players}`, `10 GB · ${t.storage}`, `100 MB · ${t.upload}`, `${t.quality}: ${t.high}`, t.themes, t.effects, `${t.ads}: ${t.yes}`],
    pro: [`99* · ${t.players}`, `20 GB · ${t.storage}`, `100 MB · ${t.upload}`, `${t.quality}: ${t.original}`, t.themes, t.effects, `${t.ads}: ${t.yes}`]
  };
  const planDetails: Record<PlanCode, string[]> = locale === "ru" ? {
    free: ["До 6 игроков в комнате", "120 MB общего медиахранилища", "Загрузка файлов до 10 MB", "Обычный уровень доступа к скачиванию", "Реклама в поддерживаемых местах приложения"],
    holidaypass: ["Все возможности тарифа Pro на 24 часа", "До 99 игроков в комнате*", "20 GB общего медиахранилища", "Доступ к исходным загруженным файлам", "Без рекламы, премиальные темы и эффекты"],
    plus: ["До 16 игроков в комнате", "10 GB общего медиахранилища", "Загрузка файлов до 100 MB", "Расширенный уровень доступа к скачиванию", "Премиальные темы и дополнительные эффекты", "Без рекламы"],
    pro: ["До 99 игроков в комнате*", "20 GB общего медиахранилища", "Загрузка файлов до 100 MB", "Доступ к исходному загруженному файлу", "Все темы, эффекты и расширенные инструменты Big Screen", "Без рекламы"]
  } : {
    free: ["Up to 6 players per room", "120 MB shared media storage", "Uploads up to 10 MB", "Standard download access", "Ads in supported app placements"],
    holidaypass: ["All Pro features for 24 hours", "Up to 99 players per room*", "20 GB shared media storage", "Access to original uploaded files", "Ad-free, premium themes and effects"],
    plus: ["Up to 16 players per room", "10 GB shared media storage", "Uploads up to 100 MB", "Enhanced download access", "Premium themes and extra player effects", "Ad-free"],
    pro: ["Up to 99 players per room*", "20 GB shared media storage", "Uploads up to 100 MB", "Access to the original uploaded file", "All themes, effects, and extended Big Screen tools", "Ad-free"]
  };
  const detailName = detailsPlan === "holidaypass" ? t.holidayName : detailsPlan === "pro" ? t.proName : detailsPlan === "plus" ? t.plusName : t.freeName;
  const detailPrice = plans.find(plan => plan.code === detailsPlan)?.price ?? "$0";
  const detailSuffix = detailsPlan === "holidaypass" ? t.oneTime : detailsPlan === "free" ? "" : t.monthly;
  const detailIsCurrent = detailsPlan === active;

  return <main className="billing-page">
    <button className="back-link" onClick={onBack}><ArrowLeft size={16}/>{t.back}</button>
    <header className="billing-heading">
      <div className="eyebrow"><span className="eyebrow-dot"/>{t.eyebrow}</div>
      <h1>{t.title}</h1>
      <p>{t.subtitle}</p>
    </header>

    {!account ? <section className="billing-login">
      <div className="billing-icon"><LockKeyhole size={25}/></div>
      <h2>{t.loginTitle}</h2><p>{t.loginNote}</p>
      <a className="button primary" href="/api/v1/auth/google">{t.signIn}</a>
    </section> : loading ? <div className="billing-loading"><LoaderCircle className="spin"/>{t.loading}</div> : error && !billing ? <section className="billing-login"><p className="inline-error">{error}</p><button className="button secondary" onClick={() => void load()}>{t.loadError}</button></section> : <>
      <section className="billing-current">
        <div><span className="eyebrow">{t.current}</span><h2>{planName}</h2><p>{t.status}: {statusLabel}</p></div>
        <div className="billing-current-icon"><Crown size={25}/></div>
        {billing?.developmentOverride && <div className="billing-override"><FlaskConical size={14}/>{t.override}{billing.developmentOverrideExpiresAt ? ` · ${t.expires}: ${new Date(billing.developmentOverrideExpiresAt).toLocaleString(locale === "ru" ? "ru-RU" : "en-GB")}` : ` · ${t.never}`}</div>}
      </section>

      <section className="billing-benefits">
        <div className="billing-section-heading"><div className="eyebrow">{t.featuresTitle}</div><span>{planName}</span></div>
        <div className="billing-benefit-grid">
          <div><span>{t.players}</span><strong>{players}</strong></div>
          <div><span>{t.storage}</span><strong>{formatBytes(storage)}</strong><small>{t.storageNote}</small></div>
          <div><span>{t.upload}</span><strong>{formatBytes(upload)}</strong></div>
          <div><span>{t.quality}</span><strong>{qualityLabel}</strong><small>{qualityDescription} {t.qualityNote}</small></div>
          <div><span>{t.themes}</span><strong>{e["room.theme.custom"] ? t.yes : t.no}</strong></div>
          <div><span>{t.effects}</span><strong>{e["social.effects.extended"] ? t.yes : t.no}</strong></div>
          <div><span>{t.ads}</span><strong>{e["ads.removal"] ? t.yes : t.no}</strong></div>
        </div>
      </section>

      <section className="billing-plans">
        {plans.map(plan => {
          const isCurrent = plan.code === active;
          const name = plan.code === "free" ? t.freeName : plan.code === "plus" ? t.plusName : plan.code === "pro" ? t.proName : t.holidayName;
          const description = plan.code === "free" ? t.freeDesc : plan.code === "plus" ? t.plusDesc : plan.code === "pro" ? t.proDesc : t.holidayDesc;
          const priceSuffix = plan.code === "holidaypass" ? t.oneTime : plan.code === "free" ? "" : t.monthly;
          return <article key={plan.code} className={`billing-plan ${plan.featured ? "featured" : ""} ${isCurrent ? "is-current" : ""}`}>
            {isCurrent && <span className="billing-current-tag"><Check size={12}/>{t.currentPlan}</span>}
            <div className="billing-plan-title"><h2>{name}</h2>{plan.code === "pro" && <Crown size={19}/>}</div>
            <div className="billing-price">{plan.price}<small>{priceSuffix}</small></div>
            <p>{description}</p>
            <ul>{featureRows[plan.code].map(feature => <li key={feature}><Check size={14}/>{feature}</li>)}</ul>
            <button className={isCurrent ? "button secondary wide" : "button primary wide"} onClick={() => { setPurchaseNotice(false); setDetailsPlan(plan.code); }}>{t.details}</button>
          </article>;
        })}
      </section>
      <p className="billing-reference">{t.reference}</p>

      {billing?.developmentToolsAvailable && <section className="billing-dev">
        <div className="billing-dev-heading"><div className="billing-dev-icon"><FlaskConical size={18}/></div><div><h2>{t.devTitle}</h2><p>{t.devNote}</p></div></div>
        <div className="billing-dev-controls">
          <label className="field"><span>{t.devSelect}</span><select value={selected} onChange={event => setSelected(event.target.value as PlanCode)}>
            <option value="free">Free</option><option value="holidaypass">HolidayPass (24h)</option><option value="plus">Plus</option><option value="pro">Pro</option>
          </select></label>
          <button className="button primary" onClick={() => void applyTestPlan()} disabled={saving || selected === active && billing?.developmentOverride}>
            {saving ? <LoaderCircle className="spin" size={16}/> : <Sparkles size={16}/>} {t.apply}
          </button>
        </div>
        {notice && <p className="billing-success"><ShieldCheck size={15}/>{notice}</p>}
        {error && <p className="inline-error">{error}</p>}
      </section>}
      {!billing?.developmentToolsAvailable && <section className="billing-no-payment"><h3>{t.noPayment}</h3><p>{t.noPaymentNote}</p></section>}
    </>}

    {detailsPlan && <div className="billing-modal-backdrop" role="presentation" onMouseDown={event => { if (event.target === event.currentTarget) setDetailsPlan(null); }}>
      <section className="billing-plan-modal" role="dialog" aria-modal="true" aria-labelledby="billing-plan-modal-title">
        <button className="billing-modal-close" onClick={() => setDetailsPlan(null)} aria-label={t.close}><X size={18}/></button>
        <div className="eyebrow">{t.detailsTitle}</div>
        <h2 id="billing-plan-modal-title">{detailName}</h2>
        <div className="billing-price">{detailPrice}<small>{detailSuffix}</small></div>
        <ul>{planDetails[detailsPlan].map(item => <li key={item}><Check size={15}/>{item}</li>)}</ul>
        <p className="billing-modal-note">{t.noPaymentNote}</p>{purchaseNotice && <p className="billing-success"><ShieldCheck size={15}/>{t.purchaseSoon}</p>}
        <div className="billing-modal-actions">
          <button className="button secondary" onClick={() => setDetailsPlan(null)}>{t.close}</button>
          <button className="button primary" disabled={detailIsCurrent} onClick={() => setPurchaseNotice(true)}>{detailIsCurrent ? t.currentPlan : t.purchase}</button>
        </div>
      </section>
    </div>}
  </main>;
}
