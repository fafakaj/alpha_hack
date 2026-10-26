import { Button } from '@alfalab/core-components/button';
import { Segment, SegmentedControl } from '@alfalab/core-components/segmented-control';
import { LabeledSlider } from '../components/LabeledSlider';
import { Switch } from '@alfalab/core-components/switch';
import { Typography } from '@alfalab/core-components/typography';
import { CheckmarkCircleMIcon } from '@alfalab/icons-glyph/CheckmarkCircleMIcon';
import { ClockMIcon } from '@alfalab/icons-glyph/ClockMIcon';
import { CrossCircleMIcon } from '@alfalab/icons-glyph/CrossCircleMIcon';
import { ExclamationCircleMIcon } from '@alfalab/icons-glyph/ExclamationCircleMIcon';
import { useEffect, useState } from 'react';
import { useNavigate, useSearchParams } from 'react-router-dom';
import { ApiError, api } from '../api/client';
import { DecisionPassport, outcomeTitle, paymentCushion, reliability } from '../components/DecisionPassport';
import { IconTile, type GlyphIcon } from '../components/Glyph';
import { CollateralFields, completePledge, pledgeFromParams, pledgeParams, type PledgeDraft } from '../components/CollateralFields';
import { AnimatedNumber } from '../components/Motion';
import { formatPercent, formatRub, formatRubShort } from '../domain/money';
import { allProducts, productById } from '../domain/products';
import type { Alternative, Decision, ProductId } from '../domain/types';
import { useBankCashflow, usePersona } from '../state/usePersona';

const SHORT_NAME: Record<ProductId, string> = {
  overdraft: 'Овердрафт',
  express: 'Экспресс',
  growth: 'На развитие',
  secured: 'Под залог',
};

const OUTCOME_VIEW: Record<Decision['outcome'], { icon: GlyphIcon; tone: 'positive' | 'attention' | 'accent' | 'neutral'; hint: string }> = {
  APPROVED: { icon: CheckmarkCircleMIcon, tone: 'positive', hint: 'Предварительно одобряем на этих условиях' },
  COUNTER_OFFER: { icon: ExclamationCircleMIcon, tone: 'attention', hint: 'Запрошенную сумму бизнес не потянет — предлагаем другие условия' },
  // Срок аналитика зависит от продукта — подставляется из каталога (reviewTime)
  MANUAL_REVIEW: { icon: ClockMIcon, tone: 'neutral', hint: 'Решение примет кредитный аналитик, обычно' },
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
  const { persona } = usePersona();
  const initialProduct = (params.get('product') as ProductId) || persona.demoRequest.productId;
  const [productId, setProductId] = useState<ProductId>(initialProduct);
  const product = productById(productId);
  // Поле может временно выходить за границы, пока клиент печатает; в расчёт идут только допустимые значения
  const [amountInput, setAmountInput] = useState<number | ''>(() => clamp(Number(params.get('amount')) || persona.demoRequest.amount, product.minAmount, product.maxAmount));
  const [termInput, setTermInput] = useState<number | ''>(() => clamp(Number(params.get('term')) || persona.demoRequest.termMonths, product.minTerm, product.maxTerm));
  const amount = clamp(Number(amountInput) || product.minAmount, product.minAmount, product.maxAmount);
  const term = clamp(Number(termInput) || product.minTerm, product.minTerm, product.maxTerm);
  const [umbrella, setUmbrella] = useState(params.get('umbrella') === '1');
  const [collateral, setCollateral] = useState(product.collateral === 'required');
  // Оценка залога: из ссылки, иначе из демо-сценария компании. Без неё сервер не ограничит сумму залогом
  const [pledge, setPledge] = useState<PledgeDraft>(() => pledgeFromParams(params) ?? persona.demoRequest.pledge ?? {});
  const fullPledge = collateral ? completePledge(pledge) : undefined;
  // Овердрафт уже подключён — второй не выдаём, поэтому калькулятор без явного продукта открываем на экспресс-кредите
  const { activeOverdraft } = useBankCashflow();
  const [defaultChecked, setDefaultChecked] = useState(params.has('product'));
  useEffect(() => {
    if (defaultChecked || activeOverdraft === undefined) return;
    setDefaultChecked(true);
    if (activeOverdraft && productId === 'overdraft') pick('express');
  }, [activeOverdraft, defaultChecked]);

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
  // Сервер не принял параметры (422: например, сумма или срок вне границ продукта) — показываем его объяснение
  const [refusal, setRefusal] = useState<{ key: string; detail: string } | null>(null);
  const key = `${persona.company.inn}|${productId}|${amount}|${term}|${collateral}|${umbrella}|${fullPledge?.type}|${fullPledge?.value}`;
  useEffect(() => {
    let alive = true;
    const t = window.setTimeout(() => {
      api
        .simulate(persona.company.inn, { productId, amount, termMonths: term, collateral, umbrella, pledge: fullPledge })
        .then((d) => {
          if (!alive) return;
          setRemote({ key, decision: d });
          setOffline(false);
          setRefusal(null);
        })
        .catch((e: unknown) => {
          if (!alive) return;
          if (e instanceof ApiError && e.status === 422) setRefusal({ key, detail: e.message });
          else setOffline(true);
        });
    }, 250);
    return () => {
      alive = false;
      window.clearTimeout(t);
    };
  }, [key, persona.company.inn, productId, amount, term, collateral, umbrella]);
  const fresh = remote?.key === key;
  const rejected = refusal?.key === key ? refusal.detail.replace(/\.?$/, '.') : null;
  const decision = remote?.decision;
  // Клиент другого банка: отказ по отраслевой оценке потока — не окончательный, конвейер попросит выписку
  const needsStatementOnly = decision?.needsStatement === true && decision.outcome === 'REJECTED';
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
          {/* На телефоне четыре продукта не помещаются в одну строку — сетка 2×2 с полными подписями */}
          <div className="calc-products-grid" role="radiogroup" aria-label="Продукт">
            {allProducts().map((p) => (
              <button key={p.id} type="button" role="radio" aria-checked={p.id === productId} className={p.id === productId ? 'active' : undefined} onClick={() => pick(p.id)}>
                {SHORT_NAME[p.id]}
              </button>
            ))}
          </div>
          <p className="calc-tagline">{product.tagline}</p>

          <LabeledSlider
            block
            size={56}
            label="Сумма"
            valueText={formatRub(amount)}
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
            <LabeledSlider
              block
              size={56}
              label="Срок"
              valueText={`${term} мес.`}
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
              hint="Госпрограмма закрывает до 50% риска банка: ставка или сумма могут стать лучше. Комиссию берёт Корпорация МСП, решение подтверждает аналитик"
            />
            <Switch
              block
              reversed
              checked={collateral}
              disabled={product.collateral !== 'optional'}
              onChange={(_, { checked }) => setCollateral(checked)}
              label="Залог"
              hint={product.collateral === 'required' ? 'Для этого продукта обязателен' : product.collateral === 'none' ? 'Для этого продукта не нужен' : 'Недвижимость или оборудование'}
            />
          </div>
          {collateral && (
            <CollateralFields
              value={pledge}
              onChange={setPledge}
              maxByCollateral={decision?.maxAmountByCollateral !== undefined && fresh ? `Под этот залог банк даст до ${formatRubShort(decision.maxAmountByCollateral)}` : undefined}
            />
          )}
        </section>

        <aside className={`card calc-summary ${fresh ? '' : 'stale'}`} aria-live="polite">
          {!decision ? (
            <p className="muted" role={rejected ? 'alert' : undefined}>
              {rejected ?? (offline ? 'Нет связи с сервером банка — решение посчитать нельзя.' : 'Считаем решение…')}
            </p>
          ) : (
            <>
              {decision.needsStatement && (
                <div className="calc-note" role="note">
                  {decision.advice[0]}
                </div>
              )}
              {needsStatementOnly ? (
                <div className="calc-status" key="statement">
                  <IconTile icon={ExclamationCircleMIcon} tone="attention" size={48} />
                  <div>
                    <b>Нужна выписка</b>
                    <span>Без оборотов по счёту оценка только отраслевая — решим по выписке в заявке</span>
                  </div>
                </div>
              ) : (
                <div className="calc-status" key={decision.outcome}>
                  <IconTile icon={OUTCOME_VIEW[decision.outcome].icon} tone={OUTCOME_VIEW[decision.outcome].tone} size={48} />
                  <div>
                    <b>{outcomeTitle(decision.outcome)}</b>
                    <span>
                      {decision.outcome === 'REJECTED' && decision.alternatives.length === 0 ? 'Почему и что делать — ниже' : OUTCOME_VIEW[decision.outcome].hint}
                      {decision.outcome === 'MANUAL_REVIEW' && ` ${product.reviewTime}`}
                    </span>
                  </div>
                </div>
              )}

              {decision.offer ? (
                <>
                  <div className="calc-main">
                    <span>{revolving ? 'Проценты, если весь лимит занят 10 дней' : 'Ежемесячный платёж'}</span>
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
                    {revolving && decision.offer.limitFeePerYear !== undefined && decision.offer.limitFeePerYear > 0 && (
                      <div>
                        <dt>Плата за лимит</dt>
                        <dd>{formatRub(decision.offer.limitFeePerYear)} в год</dd>
                      </div>
                    )}
                  </dl>
                </>
              ) : (
                <p className="calc-empty">
                  {needsStatementOnly
                    ? 'Подайте заявку — банк попросит выписку за 6 месяцев и посчитает по фактическим оборотам.'
                    : decision.alternatives.length > 0
                      ? 'По этим параметрам предложения нет. Посмотрите варианты ниже или измените сумму и срок.'
                      : 'По этим параметрам предложения нет. Почему — ниже, в разделе «Почему такое решение».'}
                </p>
              )}

              <Button
                view="accent"
                size={56}
                block
                disabled={decision.outcome === 'REJECTED' && !needsStatementOnly}
                onClick={() =>
                  navigate(
                    `/app/apply/${productId}?amount=${decision.offer?.amount ?? amount}&term=${decision.offer?.termMonths ?? term}&umbrella=${umbrella ? 1 : 0}&collateral=${collateral ? 1 : 0}${pledgeParams(fullPledge)}&source=simulator`,
                  )
                }
              >
                {needsStatementOnly ? 'Подать заявку с выпиской' : decision.outcome === 'COUNTER_OFFER' ? 'Оформить на этих условиях' : 'Оформить заявку'}
              </Button>
              <p className="calc-note">
                {rejected && !fresh ? `${rejected} ` : offline ? 'Сервер банка недоступен. ' : fresh ? '' : 'Пересчитываем… '}Условия предварительные, итоговое решение — после проверки заявки.
              </p>
            </>
          )}
        </aside>
      </div>

      {decision && decision.alternatives.length > 0 && (
        <section className="calc-section">
          <h2>Что можно изменить</h2>
          <p className="muted">Каждый вариант заново проходит модель риска и политику банка: у него свой запас на платежи, а не тот, что у запрошенной суммы</p>
          <div className="calc-alternatives">
            {decision.alternatives.map((a, i) => (
              <button key={a.title} className="calc-alt" style={{ animationDelay: `${i * 80}ms` }} onClick={() => applyAlternative(a)}>
                <span className="calc-alt-title">{alternativeLabel(a, term)}</span>
                <b>{formatRubShort(a.offer.amount)}</b>
                <span>
                  {a.offer.termMonths} мес. · {formatPercent(a.offer.rate)} · {formatRub(a.offer.monthlyPayment)} в месяц · запас ×{ratio(a.dscr)}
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
              {/* Текст про выписку уже показан плашкой над результатом */}
              <DecisionPassport decision={decision.needsStatement ? { ...decision, advice: decision.advice.slice(1) } : decision} compact />
            </div>
          </div>
          {decision.modelVersion && (
            <div>
              <h2>Как банк оценил бизнес</h2>
              <dl className="card calc-metrics">
                <div>
                  <dt>Надёжность бизнеса</dt>
                  <dd>{reliability(decision)}</dd>
                  <dd className="calc-metric-note">По сроку бизнеса, кредитной истории, оборотам и динамике выручки</dd>
                </div>
                <div>
                  <dt>{decision.outcome === 'COUNTER_OFFER' ? 'Запас на платежи при запрошенной сумме' : 'Запас на платежи'}</dt>
                  <dd className={decision.dscr < 1.25 ? 'warn' : undefined}>×{ratio(decision.dscr)}</dd>
                  <dd className="calc-metric-note">Во сколько раз деньги бизнеса покрывают все платежи по кредитам. Банку нужно от ×1,25 — {paymentCushion(decision)}</dd>
                </div>
                {decision.outcome !== 'REJECTED' && (
                  // Лимит политики, а не только расчёт по потоку: у овердрафта его чаще ограничивает оборот
                  <div>
                    <dt>Можно взять до</dt>
                    <dd>{formatRubShort(decision.limit)}</dd>
                    <dd className="calc-metric-note">
                      Меньшее из: сколько выдерживает поток бизнеса на этот срок ({formatRubShort(decision.maxAmountByDscr)}),{' '}
                      {product.id === 'overdraft' ? `${Math.round(product.turnoverMultiplier * 100)}% месячного оборота` : `оборот за ${product.turnoverMultiplier} мес.`} и{' '}
                      максимум продукта
                    </dd>
                  </div>
                )}
                {decision.maxAmountByCollateral !== undefined && (
                  <div>
                    <dt>Под залог до</dt>
                    <dd className={decision.maxAmountByCollateral < amount ? 'warn' : undefined}>{formatRubShort(decision.maxAmountByCollateral)}</dd>
                    <dd className="calc-metric-note">Недвижимость — до 70% оценки, оборудование — до 50%: дисконт на случай продажи залога</dd>
                  </div>
                )}
              </dl>
            </div>
          )}
        </section>
      )}
    </main>
  );
}
