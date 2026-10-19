import { Button } from '@alfalab/core-components/button';
import { Input } from '@alfalab/core-components/input';
import { Typography } from '@alfalab/core-components/typography';
import { useMemo, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { formatPercent, formatRubShort } from '../domain/money';
import { PRODUCTS } from '../domain/products';
import type { ProductId } from '../domain/types';

interface Goal {
  id: string;
  emoji: string;
  title: string;
  products: ProductId[];
  keywords: string[];
}

const GOALS: Goal[] = [
  { id: 'gap', emoji: '⏳', title: 'Не хватает на зарплату или налоги', products: ['overdraft'], keywords: ['зарплат', 'налог', 'разрыв', 'аренд', 'ндс'] },
  { id: 'stock', emoji: '📦', title: 'Закупить товар или сырьё', products: ['express', 'overdraft'], keywords: ['закуп', 'товар', 'сырь', 'поставщ'] },
  { id: 'equipment', emoji: '⚙️', title: 'Купить оборудование', products: ['express', 'growth'], keywords: ['оборуд', 'кофемашин', 'станок', 'печь', 'техник'] },
  { id: 'growth', emoji: '🏪', title: 'Открыть новую точку', products: ['growth'], keywords: ['точк', 'филиал', 'открыт', 'ремонт', 'расшир'] },
  { id: 'transport', emoji: '🚚', title: 'Купить транспорт', products: ['growth', 'secured'], keywords: ['машин', 'тягач', 'грузовик', 'транспорт', 'авто'] },
  { id: 'realty', emoji: '🏭', title: 'Недвижимость или модернизация', products: ['secured'], keywords: ['помещ', 'недвиж', 'цех', 'склад', 'модерниз'] },
];

/** Простое извлечение суммы и цели из текста. В целевом решении — LLM с открытыми весами + та же схема полей */
function parseNeed(text: string): { goal?: Goal; amount?: number } {
  const t = text.toLowerCase();
  const goal = GOALS.find((g) => g.keywords.some((k) => t.includes(k)));
  const m = t.match(/(\d+[.,]?\d*)\s*(млн|миллион|тыс|к\b)?/);
  let amount: number | undefined;
  if (m) {
    const n = parseFloat(m[1].replace(',', '.'));
    amount = m[2]?.startsWith('млн') || m[2]?.startsWith('миллион') ? n * 1_000_000 : m[2] === 'тыс' || m[2] === 'к' ? n * 1_000 : n;
  }
  return { goal, amount };
}

export function Products() {
  const navigate = useNavigate();
  const [goalId, setGoalId] = useState<string | null>(null);
  const [text, setText] = useState('');
  const parsed = useMemo(() => parseNeed(text), [text]);
  const goal = GOALS.find((g) => g.id === goalId) ?? parsed.goal;
  const recommended = goal?.products ?? [];
  const sorted = [...PRODUCTS].sort((a, b) => Number(recommended.includes(b.id)) - Number(recommended.includes(a.id)));
  const amountParam = parsed.amount ? `&amount=${Math.round(parsed.amount)}` : '';

  return (
    <main className="page">
      <div className="page-head">
        <Typography.Title tag="h1" view="medium">
          Зачем вам деньги?
        </Typography.Title>
        <p>Опишите задачу своими словами или выберите цель — подскажем подходящий продукт.</p>
      </div>

      <div className="card" style={{ marginBottom: 20 }}>
        <Input
          block
          size={56}
          label="Например: нужно 2 млн на кофемашину и ремонт"
          value={text}
          onChange={(_, { value }) => {
            setText(value);
            setGoalId(null);
          }}
        />
        {text && (
          <p className="small muted" style={{ margin: '10px 0 0' }}>
            Поняли так: цель — <b>{parsed.goal?.title ?? 'не распознана'}</b>
            {parsed.amount ? (
              <>
                , сумма — <b>{formatRubShort(parsed.amount)}</b>
              </>
            ) : null}
            . <span style={{ opacity: 0.7 }}>(Разбор правилами; в целевой версии — локальная LLM с открытыми весами.)</span>
          </p>
        )}
        <div className="grid-3" style={{ marginTop: 16 }}>
          {GOALS.map((g) => (
            <button key={g.id} className={`goal ${goal?.id === g.id ? 'on' : ''}`} onClick={() => setGoalId(g.id)}>
              <span className="emoji">{g.emoji}</span>
              <div style={{ marginTop: 6, fontWeight: 600 }}>{g.title}</div>
            </button>
          ))}
        </div>
      </div>

      <div className="grid-2" style={{ gridTemplateColumns: 'repeat(2, minmax(0, 1fr))' }}>
        {sorted.map((p) => {
          const top = recommended.includes(p.id);
          return (
            <div key={p.id} className="card product" style={top ? { outline: '2px solid var(--accent)' } : undefined}>
              {top && <span className="chip" style={{ alignSelf: 'flex-start', background: 'var(--color-light-bg-negative-muted)', color: 'var(--accent)' }}>Подходит под вашу задачу</span>}
              <h3>{p.name}</h3>
              <p className="muted" style={{ margin: 0 }}>
                {p.tagline}
              </p>
              <div className="facts">
                <span>
                  <span className="label">Сумма</span>
                  <br />
                  {formatRubShort(p.minAmount)} – {formatRubShort(p.maxAmount)}
                </span>
                <span>
                  <span className="label">Ставка</span>
                  <br />
                  от {formatPercent(p.baseRate)}
                </span>
                <span>
                  <span className="label">Срок</span>
                  <br />
                  {p.minTerm === p.maxTerm ? `${p.maxTerm} мес.` : `${p.minTerm}–${p.maxTerm} мес.`}
                </span>
                <span>
                  <span className="label">Решение</span>
                  <br />
                  {p.decisionTime}
                </span>
              </div>
              <div className="row" style={{ marginTop: 6 }}>
                <Button view="primary" size={40} onClick={() => navigate(`/app/apply/${p.id}?source=manual${amountParam}`)}>
                  Оформить
                </Button>
                <Button view="secondary" size={40} onClick={() => navigate(`/app/simulator?product=${p.id}${amountParam}`)}>
                  Проверить шансы
                </Button>
              </div>
            </div>
          );
        })}
      </div>
    </main>
  );
}
