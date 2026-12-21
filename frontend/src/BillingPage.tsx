import { useCallback, useEffect, useState } from "react";
import { ArrowLeft, Check, Crown, FlaskConical, LoaderCircle, LockKeyhole, ShieldCheck, Sparkles } from "lucide-react";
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
    current: "ТЕКУЩИЙ ПЛАН", active: "Текущий план", monthly: "/ месяц", oneTime: "разово · 24 часа",
    freeName: "Free", plusName: "Plus", proName: "Pro", holidayName: "HolidayPass",
    freeDesc: "Для небольших компаний и быстрых игровых вечеров.",
    plusDesc: "Больше друзей, контента и настроек комнаты.",
    proDesc: "Максимум возможностей для больших компаний.",
    holidayDesc: "Все возможности Pro на один особенный вечер.",
    choose: "Выбрать", currentPlan: "Твой план", unavailable: "Скоро",
    reference: "Ориентировочные цены в USD. Локальные цены появятся после настройки рынков и платёжного провайдера.",
    featuresTitle: "Что входит в план", players: "Игроков в комнате", packs: "Паков", storage: "Медиахранилище",
    upload: "Размер одной загрузки", quality: "Качество скачивания", themes: "Темы комнат", effects: "Эффекты для игроков",
    ads: "Без рекламы", yes: "Да", no: "Нет", standard: "Стандартное", high: "Высокое", original: "Оригинал",
    devTitle: "Тестирование подписок", devNote: "Только Development-среда. Переключение выдаёт тестовые права твоему аккаунту, не создаёт платёж и недоступно в production.",
    devSelect: "Выбрать тестовый план", apply: "Применить для теста", applied: "Тестовый план обновлён.",
    override: "Активен тестовый тариф", expires: "Тестовый доступ действует до", never: "Без срока действия",
    loginTitle: "Войди в аккаунт, чтобы управлять подпиской",
    loginNote: "Тарифы и права привязываются к аккаунту, а не к устройству.",
    signIn: "Войти через Google", loading: "Загружаем Billing…", loadError: "Не удалось загрузить информацию о подписке.",
    noPayment: "Покупки пока отключены", noPaymentNote: "Сейчас кнопки покупки не запускают оплату. Мы включим checkout только после проверки платёжного провайдера и расчётов.",
    status: "Статус", development: "Development", subscription: "Подписка", noSubscription: "Без подписки",
    month: "мес.", hours24: "24 часа"
  },
  en: {
    back: "Home", eyebrow: "YOUR ACCOUNT", title: "More ways to play.",
    subtitle: "Choose the OkParty tier for your group. Payments are not connected yet — real purchases will be enabled after payment-provider onboarding.",
    current: "CURRENT PLAN", active: "Current plan", monthly: "/ month", oneTime: "one-time · 24 hours",
    freeName: "Free", plusName: "Plus", proName: "Pro", holidayName: "HolidayPass",
    freeDesc: "For small groups and casual game nights.",
    plusDesc: "More friends, content, and room customization.",
    proDesc: "The full experience for large groups.",
    holidayDesc: "All Pro features for one special day.",
    choose: "Choose plan", currentPlan: "Your plan", unavailable: "Coming soon",
    reference: "Reference prices in USD. Local prices will be added after market and payment-provider setup.",
    featuresTitle: "Plan benefits", players: "Players per room", packs: "Packs", storage: "Media storage",
    upload: "Max upload size", quality: "Download quality", themes: "Room themes", effects: "Player effects",
    ads: "Ad-free", yes: "Included", no: "Not included", standard: "Standard", high: "High", original: "Original",
    devTitle: "Subscription testing", devNote: "Development only. Switching grants test entitlements to your account, does not create a payment, and is unavailable in production.",
    devSelect: "Select test plan", apply: "Apply test plan", applied: "Test plan updated.",
    override: "Development override active", expires: "Test access expires", never: "No expiry",
    loginTitle: "Sign in to manage your subscription",
    loginNote: "Plans and entitlements belong to your account, not to a device.",
    signIn: "Continue with Google", loading: "Loading Billing…", loadError: "Couldn't load subscription information.",
    noPayment: "Purchases are not available yet", noPaymentNote: "Purchase buttons do not start a payment today. Checkout will only be enabled after payment-provider and settlement checks.",
    status: "Status", development: "Development", subscription: "Subscription", noSubscription: "No subscription",
    month: "mo.", hours24: "24 hours"
  }
} as const;

const plans: { code: PlanCode; price: string; featured?: boolean }[] = [
  { code: "free", price: "$0" },
  { code: "plus", price: "$4.99", featured: true },
  { code: "pro", price: "$9.99" },
  { code: "holidaypass", price: "$1" }
];

function formatBytes(value: number) {
  if (value >= 1024 ** 3) return `${(value / 1024 ** 3).toFixed(value % (1024 ** 3) === 0 ? 0 : 1)} GB`;
  return `${Math.round(value / 1024 ** 2)} MB`;
}

export default function BillingPage({ locale, account, onBack }: { locale: Locale; account: Account | null; onBack: () => void }) {
  const t = copy[locale];
  const [billing, setBilling] = useState<BillingState | null>(null);
  const [selected, setSelected] = useState<PlanCode>("plus");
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

  const applyTestPlan = async (planCode: PlanCode = selected) => {
    if (!billing?.developmentToolsAvailable || !account) return;
    setSaving(true);
    setError("");
    setNotice("");
    try {
      const response = await fetch("/api/v1/dev/billing/plan", {
        method: "POST",
        credentials: "include",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ planCode })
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
  const packCount = Number(e["content.max_packs"] ?? 3);
  const storage = Number(e["media.storage_bytes"] ?? 125829120);
  const upload = Number(e["media.max_upload_bytes"] ?? 10485760);
  const quality = String(e["media.download.quality"] ?? "standard");
  const active = billing?.planCode ?? "free";
  const planName = active === "holidaypass" ? t.holidayName : active === "pro" ? t.proName : active === "plus" ? t.plusName : t.freeName;
  const statusLabel = billing?.subscriptionStatus === "development_override" ? t.development : billing?.subscriptionStatus ?? t.noSubscription;
  const planFeatures: Record<PlanCode, string[]> = {
    free: [`6 · ${t.players}`, `3 ${t.packs}`, `120 MB · ${t.storage}`, t.standard],
    plus: [`16 · ${t.players}`, `100 ${t.packs}`, `20 GB · ${t.storage}`, t.high, t.themes, t.effects, t.ads],
    pro: [`99* · ${t.players}`, `500 ${t.packs}`, `100 GB · ${t.storage}`, t.original, t.themes, t.effects, t.ads],
    holidaypass: [t.proName, t.hours24, locale === "ru" ? "Без автопродления" : "No auto-renewal"]
  };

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
            <ul>{planFeatures[plan.code].map(feature => <li key={feature}><Check size={14}/>{feature}</li>)}</ul>
            {billing?.developmentToolsAvailable
              ? <button className={isCurrent ? "button secondary wide" : "button primary wide"} onClick={() => { setSelected(plan.code); void applyTestPlan(plan.code); }} disabled={saving}>{isCurrent ? t.currentPlan : t.choose}</button>
              : <button className="button secondary wide" disabled>{isCurrent ? t.currentPlan : t.unavailable}</button>}
          </article>;
        })}
      </section>
      <p className="billing-reference">{t.reference}</p>
      <section className="billing-benefits">
        <div className="billing-section-heading"><div className="eyebrow">{t.featuresTitle}</div><span>{planName}</span></div>
        <div className="billing-benefit-grid">
          <div><span>{t.players}</span><strong>{players}</strong></div>
          <div><span>{t.packs}</span><strong>{packCount} {t.packs}</strong></div>
          <div><span>{t.storage}</span><strong>{formatBytes(storage)}</strong></div>
          <div><span>{t.upload}</span><strong>{formatBytes(upload)}</strong></div>
          <div><span>{t.quality}</span><strong>{quality === "original" ? t.original : quality === "high" ? t.high : t.standard}</strong></div>
          <div><span>{t.themes}</span><strong>{e["room.theme.custom"] ? t.yes : t.no}</strong></div>
          <div><span>{t.effects}</span><strong>{e["social.effects.extended"] ? t.yes : t.no}</strong></div>
          <div><span>{t.ads}</span><strong>{e["ads.removal"] ? t.yes : t.no}</strong></div>
        </div>
      </section>

      {billing?.developmentToolsAvailable && <section className="billing-dev">
        <div className="billing-dev-heading"><div className="billing-dev-icon"><FlaskConical size={18}/></div><div><h2>{t.devTitle}</h2><p>{t.devNote}</p></div></div>
        <div className="billing-dev-controls">
          <label className="field"><span>{t.devSelect}</span><select value={selected} onChange={event => setSelected(event.target.value as PlanCode)}>
            <option value="free">Free</option><option value="plus">Plus</option><option value="pro">Pro</option><option value="holidaypass">HolidayPass (24h)</option>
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
  </main>;
}
