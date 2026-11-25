import { IconTile, PURPOSE_ICON } from '../../../shared/ui/Glyph';
import { AnimatedNumber, useFlip } from '../../../shared/ui/Motion';
import { Button } from '@alfalab/core-components/button';
import { GatedButton } from '../../../shared/access/Gated';
import { requiredText } from '../../../shared/domain/reasons';
import { Input } from '@alfalab/core-components/input';
import { Typography } from '@alfalab/core-components/typography';
import { useCallback, useEffect, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { api } from '../api';
import type { LoanPurpose, ParsedNeed, RecommendationResult } from '../../../shared/api/dto';
import { formatPercent, formatRubShort } from '../../../shared/domain/money';
import { productById } from '../../../shared/domain/products';
import type { ProductId } from '../../../shared/domain/types';
import { usePersona } from '../state/usePersona';

interface Goal {
  purpose: LoanPurpose;
  title: string;
}

const GOALS: Goal[] = [
  { purpose: 'CASH_GAP', title: 'Не хватает на зарплату или налоги' },
  { purpose: 'INVENTORY', title: 'Закупить товар или сырьё' },
  { purpose: 'EQUIPMENT', title: 'Купить оборудование' },
  { purpose: 'NEW_LOCATION', title: 'Открыть новую точку' },
  { purpose: 'VEHICLE', title: 'Купить транспорт' },
  { purpose: 'REAL_ESTATE', title: 'Недвижимость или модернизация' },
];

const PURPOSE_TITLE: Record<LoanPurpose, string> = {
  CASH_GAP: 'кассовый разрыв',
  INVENTORY: 'закупка товара',
  EQUIPMENT: 'оборудование',
  NEW_LOCATION: 'новая точка',
  VEHICLE: 'транспорт',
  REAL_ESTATE: 'недвижимость',
  REFINANCE: 'рефинансирование',
  TENDER: 'госзакупка',
  OTHER: 'другое',
};

const OUTCOME_CHIP: Record<string, { text: string; tone: string }> = {
  APPROVED: { text: 'Предварительно одобряем', tone: 'positive' },
  COUNTER_OFFER: { text: 'На других условиях', tone: 'attention' },
  MANUAL_REVIEW: { text: 'Решит аналитик', tone: 'attention' },
  REJECTED: { text: 'Сейчас не одобрим', tone: 'negative' },
};

export function Products() {
  const navigate = useNavigate();
  const { persona } = usePersona();
  const inn = persona.company.inn;
  const [text, setText] = useState('');
  const [goal, setGoal] = useState<LoanPurpose | null>(null);
  const [result, setResult] = useState<RecommendationResult | null>(null);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const load = useCallback(
    (need: { text?: string; purpose?: LoanPurpose }) => {
      setLoading(true);
      setError(null);
      api
        .recommend(inn, need)
        .then(setResult)
        .catch((e: Error) => setError(e.message))
        .finally(() => setLoading(false));
    },
    [inn],
  );

  // Без запроса — персональные шансы по всем продуктам
  useEffect(() => load({}), [load]);

  const submitText = () => {
    if (!text.trim()) return;
    setGoal(null);
    load({ text: text.trim() });
  };

  // Карточки переезжают при новом запросе — видно, как меняется ранжирование
  const gridRef = useFlip<HTMLDivElement>([result?.products.map((r) => r.product).join()]);

  const amountParam = result?.need.amount ? `&amount=${Math.round(result.need.amount)}` : '';
  const termParam = result?.need.termMonths ? `&term=${result.need.termMonths}` : '';

  return (
    <main className="page">
      <div className="page-head">
        <Typography.Title tag="h1" view="medium">
          Зачем вам деньги?
        </Typography.Title>
        <p>Опишите задачу своими словами или выберите цель — подберём продукт под ваш бизнес и сразу покажем шансы.</p>
      </div>

      <div className="card" style={{ marginBottom: 20 }}>
        <form
          className="need-form"
          onSubmit={(e) => {
            e.preventDefault();
            submitText();
          }}
        >
          <Input block size={56} label="Например: нужно 2 млн на вторую кофейню на 3 года" value={text} onChange={(_, { value }) => setText(value)} />
          <GatedButton view="secondary" size={56} type="submit" loading={loading && !!text} reason={requiredText(text, 'Опишите задачу')}>
            Подобрать
          </GatedButton>
        </form>
        {result && result.need.source !== 'form' && <NeedSummary need={result.need} />}
        <div className="grid-3" style={{ marginTop: 16 }}>
          {GOALS.map((g) => (
            <button
              key={g.purpose}
              className={`goal ${goal === g.purpose ? 'on' : ''}`}
              onClick={() => {
                setGoal(g.purpose);
                setText('');
                load({ purpose: g.purpose });
              }}
            >
              <IconTile icon={PURPOSE_ICON[g.purpose]} size={40} />
              <span>{g.title}</span>
            </button>
          ))}
        </div>
      </div>

      {error && <div className="card muted">Не получилось подобрать: {error}</div>}
      {result?.nothingFits && <div className="nothing-fits">{result.nothingFits}</div>}

      {result && (
        <>
          <div ref={gridRef} className="product-grid" style={{ opacity: loading ? 0.6 : 1, transition: 'opacity .2s' }}>
            {result.products.map((r, index) => {
              const id = r.product.toLowerCase() as ProductId;
              const p = productById(id);
              const chip = r.outcome ? OUTCOME_CHIP[r.outcome] : null;
              const best = index === 0 && r.eligible;
              return (
                <div key={r.product} data-flip-key={r.product} className={`card product ${r.eligible ? '' : 'ineligible'}`} style={best ? { outline: '2px solid var(--accent)' } : undefined}>
                  <div className="row" style={{ justifyContent: 'space-between', alignItems: 'center' }}>
                    {best ? <span className="chip best">Лучший вариант для вас</span> : <span />}
                    {chip && <span className={`chip tone-${chip.tone}`}>{chip.text}</span>}
                  </div>
                  <h3>{p.name}</h3>
                  {r.eligible && (
                    <div className="match-formula" aria-label={`Шанс одобрения ${Math.round(r.approvalChance * 100)}% × ценность для вас ${Math.round(r.clientValue * 100)}%`}>
                      <Meter label="Шанс одобрения" value={r.approvalChance} />
                      <span className="op">×</span>
                      <Meter label="Ценность для вас" value={r.clientValue} />
                      <span className="op">=</span>
                      <Meter label="Соответствие" value={r.score} strong />
                    </div>
                  )}
                  <ul className="why-list">
                    {/* Первая причина — у кнопки, остальное списком */}
                    {(r.eligible ? r.why : r.whyNot.slice(1)).map((w) => (
                      <li key={w}>{w}</li>
                    ))}
                  </ul>
                  <div className="facts">
                    <span>
                      <span className="label">Сумма</span>
                      <br />
                      {formatRubShort(p.minAmount)} – {formatRubShort(p.maxAmount)}
                    </span>
                    <span>
                      <span className="label">Ставка</span>
                      <br />
                      {r.offer ? formatPercent(r.offer.rate) : `от ${formatPercent(p.baseRate)}`}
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
                  <div className="row" style={{ marginTop: 6, alignItems: 'flex-start' }}>
                    <GatedButton view="accent" size={40} reason={r.eligible ? null : (r.whyNot[0] ?? 'Сейчас продукт недоступен')} onClick={() => navigate(`/app/apply/${id}?source=manual${amountParam}${termParam}`)}>
                      Оформить
                    </GatedButton>
                    <Button view="secondary" size={40} onClick={() => navigate(`/app/simulator?product=${id}${amountParam}${termParam}`)}>
                      Проверить шансы
                    </Button>
                  </div>
                </div>
              );
            })}
          </div>
          <p className="small muted" style={{ marginTop: 16 }}>
            Как считаем: соответствие = шанс одобрения (тот же движок решений, что у заявки) × ценность для вас — цель{' '}
            {Math.round(result.weights.fit * 100)}%, стоимость {Math.round(result.weights.cost * 100)}%, скорость {Math.round(result.weights.speed * 100)}%, без залога{' '}
            {Math.round(result.weights.noCollateral * 100)}%. Продукты, которые не подходят по условиям, показываем с причиной.
          </p>
        </>
      )}
    </main>
  );
}

/** Шкала со значением: заполняется при появлении и при пересчёте */
function Meter({ label, value, strong = false }: { label: string; value: number; strong?: boolean }) {
  const pct = Math.round(value * 100);
  return (
    <div className={`meter ${strong ? 'strong' : ''}`}>
      <span className="meter-label">{label}</span>
      <b>
        <AnimatedNumber value={pct} format={(n) => `${Math.round(n)}%`} />
      </b>
      <span className="meter-bar">
        <span style={{ transform: `scaleX(${value})` }} />
      </span>
    </div>
  );
}

function NeedSummary({ need }: { need: ParsedNeed }) {
  return (
    <p className="small muted" style={{ margin: '10px 0 0' }}>
      Поняли так: цель — <b>{need.purpose ? PURPOSE_TITLE[need.purpose] : 'не распознана'}</b>
      {need.amount ? (
        <>
          , сумма — <b>{formatRubShort(need.amount)}</b>
          {need.amountSource === 'radar' && ' (по прогнозу радара)'}
        </>
      ) : null}
      {need.termMonths ? (
        <>
          , срок — <b>{need.termMonths} мес.</b>
        </>
      ) : null}
      {need.termMonths ? ' ' : '. '}
      <span style={{ opacity: 0.75 }}>
        {need.source === 'llm' ? 'Запрос разобрал Альфакот; суммы сверены с вашим текстом.' : 'Запрос разобран автоматически.'}
        {need.missing.length > 0 && ` Не хватает: ${need.missing.join(', ')}.`}
      </span>
    </p>
  );
}
