import { Button } from '@alfalab/core-components/button';
import { Segment, SegmentedControl } from '@alfalab/core-components/segmented-control';
import { SliderInput } from '@alfalab/core-components/slider-input';
import { Switch } from '@alfalab/core-components/switch';
import { Typography } from '@alfalab/core-components/typography';
import { CheckmarkCircleMIcon } from '@alfalab/icons-glyph/CheckmarkCircleMIcon';
import { ClockMIcon } from '@alfalab/icons-glyph/ClockMIcon';
import { CrossCircleMIcon } from '@alfalab/icons-glyph/CrossCircleMIcon';
import { ExclamationCircleMIcon } from '@alfalab/icons-glyph/ExclamationCircleMIcon';
import { useEffect, useState } from 'react';
import { useNavigate, useSearchParams } from 'react-router-dom';
import { api } from '../api/client';
import { DecisionPassport, outcomeTitle, paymentCushion, reliability } from '../components/DecisionPassport';
import { IconTile, type GlyphIcon } from '../components/Glyph';
import { AnimatedNumber } from '../components/Motion';
import { formatPercent, formatRub, formatRubShort } from '../domain/money';
import { allProducts, currentPolicy, productById } from '../domain/products';
import type { Alternative, Decision, ProductId } from '../domain/types';
import { useCompany } from '../state/company';

const SHORT_NAME: Record<ProductId, string> = {
  overdraft: 'Овердрафт',
  express: 'Экспресс',
  growth: 'На развитие',
  secured: 'Под залог',
};

const OUTCOME_VIEW: Record<Decision['outcome'], { icon: GlyphIcon; tone: 'positive' | 'attention' | 'accent' | 'neutral'; hint: string }> = {
  APPROVED: { icon: CheckmarkCircleMIcon, tone: 'positive', hint: 'Предварительно одобряем на этих условиях' },
  COUNTER_OFFER: { icon: ExclamationCircleMIcon, tone: 'attention', hint: 'Запрошенную сумму бизнес не потянет — предлагаем другие условия' },
  MANUAL_REVIEW: { icon: ClockMIcon, tone: 'neutral', hint: 'Решение примет кредитный аналитик, обычно за 1 рабочий день' },
  REJECTED: { icon: CrossCircleMIcon, tone: 'accent', hint: 'Ниже — что изменить, чтобы получить одобрение' },
};

/** Короткое название варианта: что именно меняется относительно расчёта */
function alternativeLabel(a: Alternative, term: number): string {
  if (a.umbrella) return 'С поручительством МСП';
  if (a.offer.termMonths > term) return `Дольше: ${a.offer.termMonths} мес.`;
  return 'Меньше сумма';
}

const clamp = (v: number, lo: number, hi: number) => Math.min(hi, Math.max(lo, v));
const ratio = (v: number) => v.toLocaleString('ru-RU', { maximumFractionDigits: 2 });

export function Simulator() {
  const [params] = useSearchParams();
  const navigate = useNavigate();
  const company = useCompany();
  const inn = company.inn;
  const initialProduct = (params.get('product') as ProductId) || company.demoRequest.productId;
  const [productId, setProductId] = useState<ProductId>(initialProduct);
  const product = productById(productId);
  // Поле может временно выходить за границы, пока клиент печатает; в расчёт идут только допустимые значения
  const [amountInput, setAmountInput] = useState<number | ''>(() => clamp(Number(params.get('amount')) || company.demoRequest.amount, product.minAmount, product.maxAmount));
  const [termInput, setTermInput] = useState<number | ''>(() => clamp(Number(params.get('term')) || company.demoRequest.termMonths, product.minTerm, product.maxTerm));
  const amount = clamp(Number(amountInput) || product.minAmount, product.minAmount, product.maxAmount);
  const term = clamp(Number(termInput) || product.minTerm, product.minTerm, product.maxTerm);
  const [umbrella, setUmbrella] = useState(params.get('umbrella') === '1');
  const [collateral, setCollateral] = useState(product.collateral === 'required' || params.get('collateral') === '1');
  // Оценка залога: от неё зависят лимит (LTV) и потери банка (LGD), а значит шанс одобрения и ставка
  const [collateralValue, setCollateralValue] = useState<number>(() => Number(params.get('collateralValue')) || company.demoRequest.collateralValue || Math.round(amount * 1.6));
  const maxLtv = currentPolicy()?.maxLtv ?? 0.7;

  const pick = (id: ProductId) => {
    const p = productById(id);
    setProductId(id);
    setAmountInput(clamp(amount, p.minAmount, p.maxAmount));
    setTermInput(clamp(term, p.minTerm, p.maxTerm));
    setCollateral(p.collateral === 'required');
  };
  const applyAlternative = (a: Alternative) => {
    setAmountInput(a.offer.amount);
    setTermInput(a.offer.termMonths);
    setUmbrella(a.umbrella);
  };

  // Решение считает только API — тот же движок, что и конвейер заявки. Пока идёт пересчёт, показываем прошлый ответ
  const [remote, setRemote] = useState<{ key: string; decision: Decision } | null>(null);
  const [offline, setOffline] = useState(false);
  const key = `${inn}|${productId}|${amount}|${term}|${collateral}|${collateral ? collateralValue : 0}|${umbrella}`;
  useEffect(() => {
    let alive = true;
    const t = window.setTimeout(() => {
      api
        .simulate(inn, { productId, amount, termMonths: term, collateral, collateralValue, umbrella })
        .then((d) => {
          if (!alive) return;
          setRemote({ key, decision: d });
          setOffline(false);
        })
        .catch(() => alive && setOffline(true));
    }, 250);
    return () => {
      alive = false;
      window.clearTimeout(t);
    };
  }, [key, inn, productId, amount, term, collateral, collateralValue, umbrella]);
  const fresh = remote?.key === key;
  const decision = remote?.decision;
  const step = product.maxAmount > 30_000_000 ? 1_000_000 : product.maxAmount > 5_000_000 ? 100_000 : 50_000;
  const fixedTerm = product.minTerm === product.maxTerm;
  const revolving = productId === 'overdraft';

  return (
    <main className="page calc-page">
      <div className="page-head">
        <Typography.Title tag="h1" view="medium">
          Кредитный калькулятор
        </Typography.Title>
        <p>Предварительное решение считает тот же движок банка, что и настоящую заявку. Кредитная история от расчёта не меняется.</p>
      </div>

      <div className="calc">
        <section className="card calc-form" aria-label="Параметры кредита">
          <div className="calc-products-wrap">
            <SegmentedControl selectedId={productId} onChange={(id) => pick(id as ProductId)} size={40} className="calc-products">
              {allProducts().map((p) => (
                <Segment key={p.id} id={p.id} title={SHORT_NAME[p.id]} />
              ))}
            </SegmentedControl>
          </div>
          <p className="calc-tagline">{product.tagline}</p>

          <SliderInput
            block
            size={56}
            label="Сумма"
            value={amountInput === '' ? '' : amountInput.toLocaleString('ru-RU')}
            sliderValue={amount}
            min={product.minAmount}
            max={product.maxAmount}
            step={step}
            rightAddons="₽"
            steps={[formatRubShort(product.minAmount), formatRubShort(product.maxAmount)]}
            onChange={(_, { value }) => setAmountInput(value)}
            onBlur={() => setAmountInput(amount)}
          />

          {fixedTerm ? (
            <div className="calc-fixed">
              <span>Срок лимита</span>
              <b>{product.minTerm} мес.</b>
              <small>Продлевается автоматически, погашение — с поступлений на счёт</small>
            </div>
          ) : (
            <SliderInput
              block
              size={56}
              label="Срок"
              value={termInput}
              sliderValue={term}
              min={product.minTerm}
              max={product.maxTerm}
              step={6}
              rightAddons="мес."
              steps={[`${product.minTerm} мес.`, `${product.maxTerm} мес.`]}
              onChange={(_, { value }) => setTermInput(value)}
              onBlur={() => setTermInput(term)}
            />
          )}

          <div className="calc-options">
            <Switch
              block
              reversed
              checked={umbrella}
              onChange={(_, { checked }) => setUmbrella(checked)}
              label="Поручительство Корпорации МСП"
              hint="Госпрограмма покрывает половину возможных потерь банка: помогает, если не хватает надёжности, и снижает ставку. Платёж по силам бизнесу это не меняет"
            />
            <Switch
              block
              reversed
              checked={collateral}
              disabled={product.collateral !== 'optional'}
              onChange={(_, { checked }) => setCollateral(checked)}
              label="Залог"
              hint={product.collateral === 'required' ? 'Для этого продукта обязателен' : product.collateral === 'none' ? 'Для этого продукта не нужен' : 'Недвижимость, транспорт или оборудование'}
            />
          </div>
          {collateral && (
            <SliderInput
              block
              size={56}
              label="Оценочная стоимость залога"
              value={collateralValue.toLocaleString('ru-RU')}
              sliderValue={collateralValue}
              min={product.minAmount}
              max={product.maxAmount * 2}
              step={step}
              rightAddons="₽"
              steps={[formatRubShort(product.minAmount), formatRubShort(product.maxAmount * 2)]}
              onChange={(_, { value }) => setCollateralValue(Math.max(0, Number(value) || 0))}
              hint={
                product.collateral === 'required'
                  ? `Банк выдаёт до ${Math.round(maxLtv * 100)}% оценки залога — до ${formatRubShort(collateralValue * maxLtv)}`
                  : 'Залог снижает возможные потери банка — ставка ниже'
              }
            />
          )}
        </section>

        <aside className={`card calc-summary ${fresh ? '' : 'stale'}`} aria-live="polite">
          {!decision ? (
            <p className="muted">{offline ? 'Нет связи с сервером банка — решение посчитать нельзя.' : 'Считаем решение…'}</p>
          ) : (
            <>
              <div className="calc-status" key={decision.outcome}>
                <IconTile icon={OUTCOME_VIEW[decision.outcome].icon} tone={OUTCOME_VIEW[decision.outcome].tone} size={48} />
                <div>
                  <b>{outcomeTitle(decision.outcome)}</b>
                  <span>{OUTCOME_VIEW[decision.outcome].hint}</span>
                </div>
              </div>

              {decision.offer ? (
                <>
                  <div className="calc-main">
                    <span>{revolving ? 'Проценты, если весь лимит занят 10 дней (графика платежей нет)' : 'Ежемесячный платёж'}</span>
                    <b>
                      <AnimatedNumber value={revolving ? (decision.offer.amount * decision.offer.rate * 10) / 365 : decision.offer.monthlyPayment} format={formatRub} />
                    </b>
                  </div>
                  <dl className="calc-rows">
                    <div>
                      <dt>{revolving ? 'Лимит' : 'Сумма'}</dt>
                      <dd>
                        <AnimatedNumber value={decision.offer.amount} format={formatRub} />
                      </dd>
                    </div>
                    <div>
                      <dt>Ставка</dt>
                      <dd>{formatPercent(decision.offer.rate)} годовых</dd>
                    </div>
                    <div>
                      <dt>Срок</dt>
                      <dd>{decision.offer.termMonths} мес.</dd>
                    </div>
                    {!revolving && (
                      <div>
                        <dt>Переплата</dt>
                        <dd>{formatRub(decision.offer.overpayment)}</dd>
                      </div>
                    )}
                  </dl>
                </>
              ) : (
                <p className="calc-empty">По этим параметрам предложения нет. Посмотрите варианты ниже или измените сумму и срок.</p>
              )}

              <Button
                view="accent"
                size={56}
                block
                disabled={decision.outcome === 'REJECTED'}
                onClick={() =>
                  navigate(
                    `/app/apply/${productId}?amount=${decision.offer?.amount ?? amount}&term=${decision.offer?.termMonths ?? term}&umbrella=${umbrella ? 1 : 0}&collateral=${collateral ? 1 : 0}&collateralValue=${collateral ? collateralValue : ''}&source=simulator`,
                  )
                }
              >
                {decision.outcome === 'COUNTER_OFFER' ? 'Оформить на этих условиях' : 'Оформить заявку'}
              </Button>
              {decision.conditions.map((c) => (
                <p key={c} className="small condition">
                  {c}
                </p>
              ))}
              <p className="calc-note">
                {offline ? 'Сервер банка недоступен. ' : fresh ? '' : 'Пересчитываем… '}Условия предварительные, итоговое решение — после проверки заявки.
              </p>
            </>
          )}
        </aside>
      </div>

      {decision && decision.alternatives.length > 0 && (
        <section className="calc-section">
          <h2>Что можно изменить</h2>
          <p className="muted">Каждый вариант заново проходит модель риска и политику банка</p>
          <div className="calc-alternatives">
            {decision.alternatives.map((a, i) => (
              <button key={a.title} className="calc-alt" style={{ animationDelay: `${i * 80}ms` }} onClick={() => applyAlternative(a)}>
                <span className="calc-alt-title">{alternativeLabel(a, term)}</span>
                <b>{formatRubShort(a.offer.amount)}</b>
                <span>
                  {a.offer.termMonths} мес. · {formatPercent(a.offer.rate)} · {a.offer.revolving ? 'проценты за дни в минусе' : `${formatRub(a.offer.monthlyPayment)} в месяц`}
                </span>
                <span className="calc-alt-go">Подставить в расчёт</span>
              </button>
            ))}
          </div>
        </section>
      )}

      {decision && (
        <section className="calc-section calc-why">
          <div>
            <h2>Почему такое решение</h2>
            <div className="card">
              <DecisionPassport decision={decision} compact />
            </div>
          </div>
          {decision.modelVersion && (
            <div>
              <h2>Как банк оценил бизнес</h2>
              <dl className="card calc-metrics">
                <div>
                  <dt>Надёжность бизнеса</dt>
                  <dd>{reliability(decision)}</dd>
                  <p>По сроку бизнеса, кредитной истории, оборотам и динамике выручки</p>
                </div>
                <div>
                  <dt>Запас на платежи</dt>
                  <dd className={decision.dscr < 1.25 ? 'warn' : undefined}>×{ratio(decision.dscr)}</dd>
                  <p>
                    Во сколько раз деньги бизнеса покрывают все платежи по кредитам (с запасом на рост ставки). Банку нужно от ×
                    {(currentPolicy()?.minDscr ?? 1.25).toLocaleString('ru-RU')} — {paymentCushion(decision)}
                  </p>
                </div>
                <div>
                  <dt>Можно взять до</dt>
                  <dd>{formatRubShort(decision.maxAmountByDscr)}</dd>
                  <p>Наибольшая сумма на этот срок, при которой платежи не съедят запас</p>
                </div>
              </dl>
            </div>
          )}
        </section>
      )}
    </main>
  );
}
