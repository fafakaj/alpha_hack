import { Input } from '@alfalab/core-components/input';
import { Switch } from '@alfalab/core-components/switch';
import { Typography } from '@alfalab/core-components/typography';
import { useEffect, useState } from 'react';
import { useOutletContext } from 'react-router-dom';
import { api, type FeedCardDto } from '../../shared/api/client';
import { INDUSTRY_LABEL, type Industry } from '../../shared/domain/types';
import { useStore } from '../../shared/state/store';
import type { BankOutletContext } from './bankContext';
import { SkeletonRows } from '../../shared/ui/Loading';
import { LimitHintView, limitBreach, limitText, useLimitHint } from '../../shared/ui/LimitHint';

const KIND_LABEL: Record<FeedCardDto['kind'], string> = {
  RADAR: 'Радар',
  STATUS: 'Заявка',
  OFFER: 'Кредит',
  PROGRAM: 'Господдержка',
  NEWS: 'Новости отрасли',
  INSIGHT: 'Совет',
};

const MONTHS = ['янв', 'фев', 'мар', 'апр', 'май', 'июн', 'июл', 'авг', 'сен', 'окт', 'ноя', 'дек'];

/** Условия показа карточки человеческим языком: «Общепит · Казань · сезон: окт, ноя» */
function audienceText(c: FeedCardDto): string {
  const a = c.audience;
  const parts = [
    a.industries?.length ? a.industries.map((i) => INDUSTRY_LABEL[i.toLowerCase() as Industry] ?? i).join(', ') : null,
    a.regions?.length ? a.regions.join(', ') : null,
    a.forms?.length ? a.forms.join(', ') : null,
    a.minAgeMonths !== undefined ? `бизнесу от ${a.minAgeMonths} мес.` : null,
    a.maxAgeMonths !== undefined ? `бизнесу до ${a.maxAgeMonths} мес.` : null,
    a.months?.length ? `сезон: ${a.months.map((m) => MONTHS[m - 1]).join(', ')}` : null,
    c.startsOn || c.endsOn ? `даты: ${c.startsOn ? `с ${new Date(c.startsOn).toLocaleDateString('ru-RU')}` : ''} ${c.endsOn ? `по ${new Date(c.endsOn).toLocaleDateString('ru-RU')}` : ''}`.trim() : null,
  ].filter(Boolean);
  return parts.length ? parts.join(' · ') : 'Все клиенты';
}

// Системные карточки: строятся по данным конвейера и прогноза, это сервис клиенту, а не реклама — банк их не выключает
const SYSTEM_CARDS = [
  { title: 'Радар: овердрафт под кассовый разрыв', rule: 'Разрыв ближе 30 дней, не структурный, нет действующего или открытого овердрафта, движок одобряет', weight: '100' },
  { title: 'Радар: структурный отток', rule: 'Больше 40% дней в минусе или минус к концу горизонта — совет вместо кредита', weight: '99' },
  { title: 'Статусы заявок', rule: 'Нужна выписка, одобрено, контроферта, у аналитика, отказ с планом, выдано; больше двух — одна сводная', weight: '60–95' },
];

export function BackofficeFeed() {
  const { bank } = useOutletContext<BankOutletContext>();
  const { refresh } = useStore();
  const [cards, setCards] = useState<FeedCardDto[] | null>(null);
  const [drafts, setDrafts] = useState<Record<string, string>>({});
  const [error, setError] = useState<string | null>(null);
  const canEdit = bank.isMarketing;

  useEffect(() => {
    api
      .feedCards()
      .then(setCards)
      .catch((e: Error) => setError(e.message));
  }, []);

  const save = async (card: FeedCardDto, enabled: boolean, priority: number) => {
    setError(null);
    try {
      const saved = await api.configureCard(card.id, enabled, priority);
      setCards((list) => list?.map((c) => (c.id === saved.id ? saved : c)) ?? null);
      setDrafts(({ [card.id]: _, ...rest }) => rest);
      void refresh();
    } catch (e) {
      setError((e as Error).message);
    }
  };

  const commitPriority = (card: FeedCardDto) => {
    const draft = drafts[card.id];
    if (draft === undefined) return;
    const value = Number(draft);
    if (!Number.isInteger(value) || value < 0 || value > 100) {
      setError('Приоритет — целое число от 0 до 100');
      return;
    }
    if (value !== card.priority) void save(card, card.enabled, value);
  };

  const sorted = [...(cards ?? [])].sort((a, b) => Number(b.enabled) - Number(a.enabled) || b.priority - a.priority || a.id.localeCompare(b.id));

  return (
    <main className="page">
      <div className="page-head">
        <Typography.Title tag="h1" view="medium">
          Лента клиентов
        </Typography.Title>
        <p>
          Материалы ленты — данные, а не код. Сервер отбирает их по профилю клиента: к приоритету прибавляются бонусы за совпадение отрасли (+25), региона (+20), возраста
          бизнеса (+30) и сезона (+15). Клиент видит причины в «Почему я это вижу».
        </p>
      </div>

      {!canEdit && (
        <div className="card bo-note" role="note">
          Вы можете смотреть ленту. Материалами и приоритетом управляет маркетинг.
        </div>
      )}
      {error && (
        <div className="card bo-note bad" role="alert">
          {error}
        </div>
      )}

      <section className="card" aria-labelledby="system-cards">
        <h3 id="system-cards">Системные карточки</h3>
        <p className="small muted" style={{ margin: '4px 0 12px' }}>
          Строятся по прогнозу и статусам заявок — правило на сервере, выключить нельзя.
        </p>
        <div className="table-scroll" tabIndex={0} role="region" aria-label="Системные карточки">
          <table className="table">
            <thead>
              <tr>
                <th>Карточка</th>
                <th>Когда показываем</th>
                <th className="num">Вес</th>
              </tr>
            </thead>
            <tbody>
              {SYSTEM_CARDS.map((c) => (
                <tr key={c.title}>
                  <td>
                    <b>{c.title}</b>
                  </td>
                  <td className="small">{c.rule}</td>
                  <td className="num">{c.weight}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </section>

      <section className="stack" style={{ marginTop: 20 }} aria-label="Материалы ленты">
        {cards === null && !error && (
          <div className="card">
            <SkeletonRows rows={3} label="Загружаем материалы…" />
          </div>
        )}
        {sorted.map((c) => (
          <article key={c.id} className={`card bo-feed-card ${c.enabled ? '' : 'off'}`}>
            <div className="bo-feed-main">
              <div className="feed-kind">
                {KIND_LABEL[c.kind]} · <code>{c.id}</code>
              </div>
              <h4>{c.title}</h4>
              <p className="small muted">{c.body}</p>
              <dl className="bo-feed-meta">
                <dt>Кому</dt>
                <dd>{audienceText(c)}</dd>
                {c.boosts.length > 0 && (
                  <>
                    <dt>Поднимаем</dt>
                    <dd>{c.boosts.map((b) => `+${b.weight}: ${b.why}`).join('; ')}</dd>
                  </>
                )}
                {c.action && (
                  <>
                    <dt>Кнопка</dt>
                    <dd>
                      {c.action.label} → <code>{c.action.to}</code>
                    </dd>
                  </>
                )}
                {c.updatedBy && (
                  <>
                    <dt>Изменено</dt>
                    <dd>
                      {c.updatedBy}, {c.updatedAt ? new Date(c.updatedAt).toLocaleString('ru-RU') : ''}
                    </dd>
                  </>
                )}
              </dl>
            </div>
            <div className="bo-feed-controls">
              {canEdit ? (
                <Switch
                  checked={c.enabled}
                  onChange={(_, { checked }) => void save(c, checked, c.priority)}
                  label={c.enabled ? 'Показываем' : 'Выключена'}
                />
              ) : <span>{c.enabled ? 'Показываем' : 'Выключена'}</span>}
              {/* Без прав на ленту — приоритет текстом: выключенное поле читается плохо (контраст подписи ниже AA) */}
              {canEdit ? (
                <PriorityInput
                  value={drafts[c.id] ?? String(c.priority)}
                  onValue={(value) => setDrafts((d) => ({ ...d, [c.id]: value }))}
                  onCommit={() => commitPriority(c)}
                />
              ) : (
                <p className="small" style={{ margin: 0 }}>
                  Приоритет: <b>{c.priority}</b> из 100
                </p>
              )}
            </div>
          </article>
        ))}
      </section>
    </main>
  );
}

/** Приоритет карточки 0–100: больше 100 сразу становится 100, рядом подсказка на 5 секунд */
function PriorityInput({ value, onValue, onCommit }: { value: string; onValue(value: string): void; onCommit(): void }) {
  const { hint, show } = useLimitHint();
  return (
    <div className="limit-field">
      <Input
        label="Приоритет, 0–100"
        size={48}
        inputMode="numeric"
        value={value}
        onChange={(_, { value: raw }) => {
          const digits = raw.replace(/\D/g, '').slice(0, 4);
          const hit = limitBreach(digits, 0, 100, 'input');
          if (hit) show(hit.side, limitText(hit.side, String(hit.value)));
          onValue(hit ? String(hit.value) : digits);
        }}
        onBlur={onCommit}
        onKeyDown={(e) => e.key === 'Enter' && onCommit()}
      />
      <LimitHintView hint={hint} />
    </div>
  );
}
