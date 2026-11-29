import { Button } from '@alfalab/core-components/button';
import { Segment, SegmentedControl } from '@alfalab/core-components/segmented-control';
import { LabeledSlider } from '../../shared/ui/LabeledSlider';
import { GatedSwitch } from '../../shared/access/Gated';
import { Switch } from '@alfalab/core-components/switch';
import { Typography } from '@alfalab/core-components/typography';
import { CheckmarkCircleMIcon } from '@alfalab/icons-glyph/CheckmarkCircleMIcon';
import { ClockMIcon } from '@alfalab/icons-glyph/ClockMIcon';
import { CrossCircleMIcon } from '@alfalab/icons-glyph/CrossCircleMIcon';
import { ExclamationCircleMIcon } from '@alfalab/icons-glyph/ExclamationCircleMIcon';
import { useEffect, useState } from 'react';
import { useNavigate, useSearchParams } from 'react-router-dom';
import { DecisionPassport, outcomeTitle, paymentCushion, reliability } from '../../shared/ui/DecisionPassport';
import { IconTile, type GlyphIcon } from '../../shared/ui/Glyph';
import { CollateralFields, completePledge, pledgeFromParams, pledgeParams, type PledgeDraft } from '../../shared/ui/CollateralFields';
import { AnimatedNumber } from '../../shared/ui/Motion';
import { OverdraftCost, overdraftCostLine } from '../../shared/ui/OverdraftCost';
import { applyChoices, clamp, counterOfferHint, draftFor, fastProbeAmount, limitZones, paymentCoverage, sliderStep, parseCreditValue, type ApplyChoice, type Draft } from '../../shared/domain/calculator';
import { LimitScale, RouteChoice } from './FastLimit';
import { LimitExplainer } from './LimitExplainer';
import { formatPercent, formatRub, formatRubShort } from '../../shared/domain/money';
import { allProducts, productById } from '../../shared/domain/products';
import type { Alternative, Decision, ProductId } from '../../shared/domain/types';
import { useBankCashflow, usePersona } from '../../shared/state/usePersona';
import { useSimulation } from '../../shared/state/useSimulation';
import { TrancheAdviceCard, canSplit, useTrancheAdvice } from '../../shared/ui/TrancheAdvisor';
import { InlineLoader } from '../../shared/ui/Loading';
import { Mascot } from '../../shared/ui/Mascot';

const SHORT_NAME: Record<ProductId, string> = {
  overdraft: 'Овердрафт',
  express: 'Экспресс',
  growth: 'На развитие',
  secured: 'Под залог',
};

const OUTCOME_VIEW: Record<Decision['outcome'], { icon: GlyphIcon; tone: 'positive' | 'attention' | 'accent' | 'neutral'; hint: string }> = {
  APPROVED: { icon: CheckmarkCircleMIcon, tone: 'positive', hint: 'Предварительно одобряем на этих условиях' },
  // Причина контроферты — с сервера (counterOfferHint)
  COUNTER_OFFER: { icon: ExclamationCircleMIcon, tone: 'attention', hint: '' },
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

const ratio = (v: number) => v.toLocaleString('ru-RU', { maximumFractionDigits: 2 });

export function Simulator() {
  const [params] = useSearchParams();
  const navigate = useNavigate();
  const { persona } = usePersona();
  const initialProduct = allProducts().find(p => p.id === params.get('product'))?.id ?? persona.demoRequest?.productId ?? 'express';
  const [productId, setProductId] = useState<ProductId>(initialProduct);
  const product = productById(productId);
  // Поле может временно выходить за границы, пока клиент печатает; в расчёт идут только допустимые значения
  // Ввод помним отдельно по каждому продукту
  const [drafts, setDrafts] = useState<Partial<Record<ProductId, Draft>>>(() => ({
    [initialProduct]: {
      amount: clamp(Number(params.get('amount')) || (persona.demoRequest?.amount ?? product.minAmount), product.minAmount, product.maxAmount),
      term: clamp(Number(params.get('term')) || (persona.demoRequest?.termMonths ?? product.minTerm), product.minTerm, product.maxTerm),
    },
  }));
  const { amount: amountInput, term: termInput } = draftFor(drafts, product, persona.demoRequest);
  const setDraft = (patch: Partial<Draft>) => setDrafts((all) => ({ ...all, [productId]: { ...draftFor(all, product, persona.demoRequest), ...patch } }));
  const setAmountInput = (value: number | string) => setDraft({ amount: value });
  const setTermInput = (value: number | string) => setDraft({ term: value });
  const enteredAmount = parseCreditValue(amountInput, product.minAmount, product.maxAmount, true);
  const enteredTerm = parseCreditValue(termInput, product.minTerm, product.maxTerm);
  const amountError = enteredAmount === null ? `Введите сумму от ${formatRubShort(product.minAmount)} до ${formatRubShort(product.maxAmount)}, максимум две цифры после запятой` : undefined;
  const termError = enteredTerm === null ? `Введите целое число от ${product.minTerm} до ${product.maxTerm}` : undefined;
  const termsError = amountError ?? termError;
  const amount = enteredAmount ?? 0;
  const term = enteredTerm ?? 0;
  const [umbrella, setUmbrella] = useState(params.get('umbrella') === '1');
  const [collateral, setCollateral] = useState(product.collateral === 'required' || params.get('collateral') === '1');
  // Оценка залога: из ссылки, иначе из демо-сценария компании. Без неё сервер не ограничит сумму залогом
  const [pledge, setPledge] = useState<PledgeDraft>(() => pledgeFromParams(params) ?? persona.demoRequest?.pledge ?? {});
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
    setDefaultChecked(true);
    const p = productById(id);
    setProductId(id);
    setCollateral(p.collateral === 'required');
  };
  const applyAlternative = (a: Alternative) => {
    setDraft({ amount: a.offer.amount, term: a.offer.termMonths });
    setUmbrella(a.umbrella);
  };

  // Решение считает только API — тот же движок, что и конвейер заявки. Пока идёт пересчёт, показываем прошлый ответ
  const sim = useSimulation(persona.company.inn, { productId, amount, termMonths: term, collateral, umbrella, pledge: fullPledge }, !termsError);
  const { offline, rejected, decisionProduct } = sim;
  const decision = termsError ? undefined : sim.decision;
  const coverage = decision && paymentCoverage(decision);
  const fresh = !termsError && sim.fresh;
  // Клиент другого банка: отказ по отраслевой оценке потока — не окончательный, конвейер попросит выписку
  const needsStatementOnly = decision?.needsStatement === true && decision.outcome === 'REJECTED';
  const top = product.maxAmount;
  const tranche = useTrancheAdvice(persona.company.inn, productId, amount, term, persona.demoRequest?.productId === productId ? persona.demoRequest.purpose : product.purposes[0], decision?.offer?.rate, null);
  const fixedTerm = product.minTerm === product.maxTerm;
  // Ответ банка не меняет ввод: клиент может запросить другую сумму и пересчитать условия.
  // Заявку смотрит аналитик, а у продукта есть лимит быстрого решения ниже: считаем и его — вдруг движок одобрит сам
  const asked = { amount, termMonths: term };
  const probeAmount = fresh ? fastProbeAmount(product, decision, asked) : null;
  const probe = useSimulation(persona.company.inn, { productId, amount: probeAmount ?? amount, termMonths: term, collateral, umbrella, pledge: fullPledge }, probeAmount !== null);
  const fastDecision = probeAmount !== null && probe.fresh && probe.decisionProduct === productId ? probe.decision : undefined;
  const zones = fresh ? limitZones(product, decision, fastDecision) : null;
  const choices = decision ? applyChoices(decision, asked, fastDecision) : [];
  const [pickedKey, setPickedKey] = useState('');
  const keyOf = (c: ApplyChoice) => `${c.route}|${c.amount}|${c.termMonths}`;
  const picked = choices.find((c) => keyOf(c) === pickedKey) ?? choices[0];
  const apply = (c: ApplyChoice) =>
    navigate(
      `/app/apply/${productId}?amount=${c.amount}&term=${c.termMonths}&umbrella=${umbrella ? 1 : 0}&collateral=${collateral ? 1 : 0}${pledgeParams(fullPledge)}${params.get('offer') && productId === params.get('product') && c.amount === Number(params.get('amount')) && c.termMonths === Number(params.get('term')) && collateral === (params.get('collateral') === '1') && !umbrella ? '&source=bank_offer&offer=' + encodeURIComponent(params.get('offer')!) : '&source=simulator'}`,
    );

  return (
    <main className="page calc-page">
      <div className="page-head calc-head">
        <div>
          <Typography.Title tag="h1" view="medium">
            Кредитный калькулятор
          </Typography.Title>
          <p>Предварительное решение считает тот же движок банка, что и настоящую заявку. Кредитная история от расчёта не меняется.</p>
        </div>
        <Mascot pose="keyboard" height={110} className="calc-head-cat" />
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
            money
            error={amountError}
            valueText={formatRub(amount)}
            value={typeof amountInput === 'number' ? amountInput.toLocaleString('ru-RU') : amountInput}
            sliderValue={enteredAmount ?? undefined}
            min={product.minAmount}
            max={top}
            step={sliderStep(top)}
            rightAddons="₽"
            steps={[formatRubShort(product.minAmount), formatRubShort(top)]}
            onValueChange={value => setAmountInput(value)}

          />
          {zones && <LimitScale zones={zones} amount={amount} product={product} />}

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
              error={termError}
              sliderValue={enteredTerm ?? undefined}
              min={product.minTerm}
              max={product.maxTerm}
              step={1}
              rightAddons="мес."
              steps={[`${product.minTerm} мес.`, `${product.maxTerm} мес.`]}
              onValueChange={value => setTermInput(value)}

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
            <GatedSwitch
              block
              reversed
              checked={collateral}
              reason={product.collateral === 'required' ? 'Для этого продукта залог обязателен' : product.collateral === 'none' ? 'Для этого продукта залог не нужен' : null}
              onChange={(_, { checked }) => setCollateral(checked)}
              label="Залог"
              hint="Недвижимость или оборудование"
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
            (termsError || rejected || offline) ? <p className="muted" role={rejected ? 'alert' : undefined}>
              {termsError ?? rejected ?? (offline ? 'Нет связи с сервером банка — решение посчитать нельзя.' : 'Считаем решение…')}
            </p> : <InlineLoader title="Считаем решение…" />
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
                      {decision.outcome === 'REJECTED' && decision.alternatives.length === 0
                        ? 'Почему и что делать — ниже'
                        : decision.outcome === 'COUNTER_OFFER'
                          ? counterOfferHint(decision)
                          : OUTCOME_VIEW[decision.outcome].hint}
                      {decision.outcome === 'MANUAL_REVIEW' && ` ${product.reviewTime}`}
                      {choices[0]?.route === 'fast' && decision.outcome === 'MANUAL_REVIEW' && `. ${formatRubShort(choices[0].amount)} банк одобрит сразу — выберите ниже`}
                    </span>
                  </div>
                </div>
              )}

              {decision.offer ? (
                <>
                  <div className="calc-main">
                    <span>{decision.offer.revolving ? 'За месяц, если занят весь лимит' : 'Ежемесячный платёж'}</span>
                    <b>
                      <AnimatedNumber value={decision.offer.monthlyPayment} format={formatRub} />
                    </b>
                  </div>
                  <dl className="calc-rows">
                    <div>
                      <dt>{decision.offer.revolving ? 'Лимит' : 'Сумма'}</dt>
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
                    {!decision.offer.revolving && (
                      <div>
                        <dt>Переплата</dt>
                        <dd>{formatRub(decision.offer.overpayment)}</dd>
                      </div>
                    )}
                  </dl>
                  {decision.offer.revolving && <OverdraftCost cost={decision.offer.revolving} />}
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

              {/* Сумма на кнопке = сумма заявки. Пока идёт пересчёт, кнопка от прошлых параметров неактивна */}
              {choices.length > 1 ? (
                <RouteChoice choices={choices} picked={picked} onPick={(c) => setPickedKey(keyOf(c))} onApply={apply} product={product} disabled={!fresh} />
              ) : (
                picked && (
                  <Button view="accent" size={56} block disabled={!fresh} onClick={() => apply(picked)}>
                    {picked.label}
                  </Button>
                )
              )}
              <p className="calc-note">
                {rejected && !fresh ? `${rejected} ` : offline ? 'Сервер банка недоступен. ' : fresh ? '' : 'Пересчитываем… '}Условия предварительные, итоговое решение — после проверки заявки.
              </p>
            </>
          )}
        </aside>
      </div>

      {canSplit(productId) && tranche.advice && (
        <section className="calc-section">
          <h2>Одной суммой или частями</h2>
          <p className="muted">Проценты — только с выданного. Этапы и даты вы введёте в заявке; здесь — сравнение за весь срок.</p>
          <TrancheAdviceCard inn={persona.company.inn} advice={tranche.advice} />
        </section>
      )}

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
                  {a.offer.termMonths} мес. · {formatPercent(a.offer.rate)} · {a.offer.revolving ? overdraftCostLine(a.offer.revolving) : `${formatRub(a.offer.monthlyPayment)} в месяц`} · запас ×{ratio(a.dscr)}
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
          {decision.modelVersion && coverage && (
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
                  <dd className={coverage.sufficient ? undefined : 'warn'}>×{ratio(decision.dscr)}</dd>
                  <dd className="calc-metric-note">Во сколько раз деньги бизнеса покрывают все платежи по кредитам. Банку нужно от ×{ratio(coverage.minimum)} — {paymentCushion(decision)}</dd>
                </div>
                {decision.outcome !== 'REJECTED' && (
                  // Лимит политики, а не только расчёт по потоку: у овердрафта его чаще ограничивает оборот
                  <div>
                    <dt>Можно взять до</dt>
                    {decision.limit >= product.minAmount ? (
                      <dd>{formatRubShort(decision.limit)}</dd>
                    ) : (
                      <dd className="warn">{decision.offer ? `${formatRubShort(decision.offer.amount)}` : '—'}</dd>
                    )}
                    <dd className="calc-metric-note">
                      {decision.limit >= product.minAmount
                        ? `На ${term} мес. — наименьшее из ограничений: потока бизнеса, оборота${collateral ? ', залога' : ''}, общего долга и максимума продукта. Разбор — ниже, в «Почему лимит именно такой»`
                        : decision.offer
                          ? `На ${term} мес. нет доступной суммы, а на ${decision.offer.termMonths} мес. — ${formatRubShort(decision.offer.amount)}: платёж меньше, поток его выдерживает`
                          : `На ${term} мес. нет доступной суммы; минимум продукта — ${formatRubShort(product.minAmount)}`}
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

      {fresh && decision && decisionProduct === productId && <LimitExplainer decision={decision} product={product} term={term} />}
    </main>
  );
}
