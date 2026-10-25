import { Button } from '@alfalab/core-components/button';
import { Switch } from '@alfalab/core-components/switch';
import { Typography } from '@alfalab/core-components/typography';
import { useEffect, useState } from 'react';
import { api, type FeedArticle, type FeedKind } from '../api/client';
import { useStore } from '../state/store';

const KIND_TITLE: Partial<Record<FeedKind, string>> = { NEWS: 'Новость', INSIGHT: 'Совет', PROGRAM: 'Госпрограмма', OFFER: 'Предложение' };
const INDUSTRY_TITLE: Record<string, string> = { HORECA: 'общепит', LOGISTICS: 'логистика', CONSTRUCTION: 'строительство', RETAIL: 'розница', MANUFACTURING: 'производство' };

function targetingText(a: FeedArticle): string {
  const t = a.targeting;
  const parts = [
    t.industries?.length ? `отрасли: ${t.industries.map((i) => INDUSTRY_TITLE[i] ?? i).join(', ')}` : null,
    t.regions?.length ? `регионы: ${t.regions.join(', ')}` : null,
    t.maxAgeMonths !== undefined && t.maxAgeMonths !== null ? `бизнесу до ${t.maxAgeMonths} мес.` : null,
    t.months?.length ? `месяцы: ${t.months.map((m) => m + 1).join(', ')}` : null,
    t.boostOnStruggle ? 'выше, если заявка не прошла' : null,
  ].filter(Boolean);
  return parts.length ? parts.join(' · ') : 'всем клиентам';
}

const EMPTY: FeedArticle = { id: '', kind: 'NEWS', title: '', body: '', source: '', targeting: {}, active: true, priority: 0, updatedAt: '' };

/** Контент-система ленты: материалы правит и включает банк, без релиза фронта. Карточки радара и статусов собирает система */
export function FeedContent() {
  const { refresh } = useStore();
  const [items, setItems] = useState<FeedArticle[] | null>(null);
  const [draft, setDraft] = useState<FeedArticle | null>(null);
  const [error, setError] = useState<string | null>(null);
  const load = () =>
    api
      .feedArticles()
      .then(setItems)
      .catch((e: Error) => setError(e.message));
  useEffect(() => {
    void load();
  }, []);

  const save = async () => {
    if (!draft) return;
    try {
      await api.saveArticle(draft);
      setDraft(null);
      setError(null);
      await load();
      await refresh();
    } catch (e) {
      setError((e as Error).message);
    }
  };

  return (
    <main className="page">
      <div className="page-head row between">
        <div>
          <Typography.Title tag="h1" view="medium">
            Контент ленты
          </Typography.Title>
          <p>Материалы, которые лента подбирает клиентам по отрасли, региону, сроку бизнеса и сезону. Изменения видны клиентам сразу.</p>
        </div>
        <Button view="accent" size={40} onClick={() => setDraft({ ...EMPTY })}>
          Новый материал
        </Button>
      </div>
      {error && <div className="card attention-card small">{error}</div>}
      {draft && (
        <div className="card feed-editor">
          <h3>{draft.updatedAt ? 'Изменить материал' : 'Новый материал'}</h3>
          <label>
            <span>Код (латиница, цифры, дефис)</span>
            <input value={draft.id} disabled={!!draft.updatedAt} onChange={(e) => setDraft({ ...draft, id: e.target.value })} />
          </label>
          <label>
            <span>Тип</span>
            <select value={draft.kind} onChange={(e) => setDraft({ ...draft, kind: e.target.value as FeedKind })}>
              {Object.entries(KIND_TITLE).map(([k, v]) => (
                <option key={k} value={k}>
                  {v}
                </option>
              ))}
            </select>
          </label>
          <label>
            <span>Заголовок</span>
            <input value={draft.title} maxLength={200} onChange={(e) => setDraft({ ...draft, title: e.target.value })} />
          </label>
          <label>
            <span>Текст</span>
            <textarea value={draft.body} maxLength={1000} rows={4} onChange={(e) => setDraft({ ...draft, body: e.target.value })} />
          </label>
          <label>
            <span>Источник</span>
            <input value={draft.source} maxLength={200} onChange={(e) => setDraft({ ...draft, source: e.target.value })} />
          </label>
          <label>
            <span>Отрасли (пусто — всем)</span>
            <select
              multiple
              value={draft.targeting.industries ?? []}
              onChange={(e) => setDraft({ ...draft, targeting: { ...draft.targeting, industries: [...e.target.selectedOptions].map((o) => o.value) } })}
            >
              {Object.entries(INDUSTRY_TITLE).map(([k, v]) => (
                <option key={k} value={k}>
                  {v}
                </option>
              ))}
            </select>
          </label>
          <label>
            <span>Приоритет (−50…50)</span>
            <input type="number" min={-50} max={50} value={draft.priority} onChange={(e) => setDraft({ ...draft, priority: Number(e.target.value) })} />
          </label>
          <div className="row">
            <Button view="accent" size={40} onClick={() => void save()}>
              Сохранить
            </Button>
            <Button view="secondary" size={40} onClick={() => setDraft(null)}>
              Отмена
            </Button>
          </div>
        </div>
      )}
      {items === null ? (
        <p className="muted">Загружаем…</p>
      ) : (
        <div className="stack">
          {items.map((a) => (
            <div key={a.id} className={`card feed-admin ${a.active ? '' : 'off'}`}>
              <div className="row between">
                <div>
                  <span className="chip">{KIND_TITLE[a.kind] ?? a.kind}</span> <b>{a.title}</b>
                  <div className="small muted">
                    {targetingText(a)} · приоритет {a.priority}
                    {a.updatedBy ? ` · изменил: ${a.updatedBy}` : ''}
                  </div>
                </div>
                <div className="row">
                  <Switch
                    checked={a.active}
                    label={a.active ? 'Показывается' : 'Выключен'}
                    onChange={(_, { checked }) =>
                      void api
                        .setArticleActive(a.id, checked)
                        .then(load)
                        .catch((e: Error) => setError(e.message))
                    }
                  />
                  <Button view="secondary" size={32} onClick={() => setDraft(a)}>
                    Изменить
                  </Button>
                </div>
              </div>
              <p className="small" style={{ margin: '8px 0 0' }}>
                {a.body}
              </p>
            </div>
          ))}
        </div>
      )}
    </main>
  );
}
