import { useEffect, useState } from "react";
import { ArrowLeft, Check, LoaderCircle, LockKeyhole } from "lucide-react";
import type { Account, ContentItem } from "./ui-models";

const req = async <T,>(path: string, init?: RequestInit): Promise<T> => {
  const response = await fetch(path, {
    ...init,
    credentials: "include",
    headers: { "Content-Type": "application/json", ...init?.headers }
  });
  if (!response.ok) {
    let message = "Ошибка сохранения";
    try { const body = await response.json(); message = body.title ?? body.error ?? message; } catch { /* empty response */ }
    throw new Error(message);
  }
  return response.status === 204 ? undefined as T : response.json() as Promise<T>;
};

export default function WhoAmIContentStudio({
  account, onBack, initialItemId
}: {
  account: Account | null;
  onBack: () => void;
  initialItemId?: string | null;
}) {
  const [title, setTitle] = useState("");
  const [description, setDescription] = useState("");
  const [identities, setIdentities] = useState("");
  const [id, setId] = useState<string | null>(null);
  const [version, setVersion] = useState(1);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");

  const edit = async (key: string) => {
    setBusy(true);
    setError("");
    try {
      const document = await req<{ item: ContentItem; payload: { identities: string[] } }>("/api/v1/content/" + key);
      setId(key);
      setVersion(document.item.currentVersion);
      setTitle(document.item.title);
      setDescription(document.item.description ?? "");
      setIdentities(document.payload.identities.join("\n"));
    } catch (e) {
      setError(e instanceof Error ? e.message : "Ошибка загрузки");
    } finally {
      setBusy(false);
    }
  };

  useEffect(() => {
    if (account && initialItemId) void edit(initialItemId);
  }, [account, initialItemId]);

  const reset = () => {
    setTitle("");
    setDescription("");
    setIdentities("");
    setId(null);
    setVersion(1);
    setError("");
  };

  const save = async () => {
    const list = identities.split(/\r?\n/).map(value => value.trim()).filter(Boolean);
    if (!title.trim() || list.length < 2) {
      setError("Укажи название и минимум две карточки.");
      return;
    }
    setBusy(true);
    setError("");
    try {
      const data = { title: title.trim(), description: description.trim() || null, payload: { identities: list } };
      if (id) {
        await req("/api/v1/content/" + id, { method: "PUT", body: JSON.stringify({ ...data, expectedVersion: version }) });
      } else {
        await req("/api/v1/content", { method: "POST", body: JSON.stringify({ contentTypeId: "whoami.identities", ...data }) });
      }
      reset();
    } catch (e) {
      setError(e instanceof Error ? e.message : "Ошибка сохранения");
    } finally {
      setBusy(false);
    }
  };

  return (
    <main className="studio-wrap studio-builder-wrap whoami-studio">
      <button className="back-link" onClick={onBack}><ArrowLeft size={16}/> Назад в Studio</button>
      <div className="studio-heading">
        <div>
          <div className="eyebrow">WHO AM I? BUILDER</div>
          <h1>Конструктор <em>«Кто я?».</em></h1>
          <p>Создавай наборы персонажей, предметов и понятий для игры.</p>
        </div>
      </div>
      {!account ? (
        <section className="studio-login">
          <LockKeyhole size={24}/><h2>Нужен аккаунт OkParty</h2>
          <p>Сохранять собственные наборы можно после входа.</p>
        </section>
      ) : (
        <section className="studio-editor studio-editor-single">
          <div className="editor-title">
            <div><div className="eyebrow">{id ? "РЕДАКТИРОВАНИЕ" : "НОВЫЙ НАБОР"}</div><h2>{id ? "Изменить набор" : "Создать набор карточек"}</h2></div>
            <span className="private-pill"><LockKeyhole size={12}/> Приватный</span>
          </div>
          <label className="field"><span>НАЗВАНИЕ</span><input value={title} onChange={event => setTitle(event.target.value)} placeholder="Например, Герои кино"/></label>
          <label className="field"><span>ОПИСАНИЕ</span><input value={description} onChange={event => setDescription(event.target.value)} placeholder="Тематика карточек"/></label>
          <label className="field">
            <span>КАРТОЧКИ · ОДНА НА СТРОКУ</span>
            <textarea className="words-editor" rows={12} value={identities} onChange={event => setIdentities(event.target.value)} placeholder={"Шрек\nГарри Поттер\nБэтмен\nМона Лиза"}/>
            <small className="editor-hint">{identities.split(/\r?\n/).filter(value => value.trim()).length} карточек · минимум 2</small>
          </label>
          <div className="editor-footer">
            <span>{identities.split(/\r?\n/).filter(value => value.trim()).length} карточек</span>
            <div>
              {id && <button className="button secondary" onClick={reset}>Отмена</button>}
              <button className="button primary" disabled={busy} onClick={() => void save()}>{busy ? <LoaderCircle className="spin" size={16}/> : <Check size={16}/>} {id ? "Сохранить" : "Создать набор"}</button>
            </div>
          </div>
          {error && <div className="inline-error">{error}</div>}
        </section>
      )}
    </main>
  );
}
