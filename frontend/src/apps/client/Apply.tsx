import { Button } from '@alfalab/core-components/button';
import { request } from '../../shared/api/client';
import { requestId } from '../../shared/api/requestId';
import { GatedButton } from '../../shared/access/Gated';
import { LabeledSlider } from '../../shared/ui/LabeledSlider';
import { Typography } from '@alfalab/core-components/typography';
import { useEffect, useState } from 'react';
import { useNavigate, useParams, useSearchParams } from 'react-router-dom';
import { useCompanyProfile, usePersona } from '../../shared/state/usePersona';
import { OverdraftCost } from '../../shared/ui/OverdraftCost';
import { clamp, counterOfferHint, sliderStep, parseCreditValue } from '../../shared/domain/calculator';
import { formatPercent, formatRub, formatRubShort } from '../../shared/domain/money';
import { consentsReason, pledgeReason } from '../../shared/domain/reasons';
import { allProducts, productById } from '../../shared/domain/products';
import type { LoanApplication, ProductId } from '../../shared/domain/types';
import { useStore } from '../../shared/state/store';
import { sendFeedEvents } from '../../shared/domain/feed';
import { CollateralFields, completePledge, pledgeFromParams, type PledgeDraft } from '../../shared/ui/CollateralFields';
import { Consent } from '../../shared/ui/Consent';
import { useSimulation } from '../../shared/state/useSimulation';
import type { PlannedTranche, TrancheAdviceRecord } from '../../shared/api/loans';
import { adviceRecord, sameTranchePlan, planProblem } from '../../shared/domain/loans';
import { TrancheAdviceCard, TranchePlanEditor, canSplit, useTrancheAdvice } from '../../shared/ui/TrancheAdvisor';
import { InlineLoader } from '../../shared/ui/Loading';

const STEPS = ['Параметры', 'Данные о бизнесе', 'Согласия и отправка'];

export function Apply() {
  const [params] = useSearchParams();
  const { applications, online } = useStore();
  const { productId = 'express' } = useParams();
  const id = params.get('draft');
  const existing = id ? applications.find(a => a.id === id && a.status === 'DRAFT' && !a.agent) : undefined;
  if (id && !existing) return <main className="page" role="status">{online === null ? 'Загружаем заявки…' : online ? 'Черновик недоступен для изменения.' : 'Не удалось загрузить заявки. Проверьте соединение.'} <a href="/app/applications">Мои заявки</a></main>;
  if (!existing && !allProducts().some(p => p.id === productId)) return <main className="page">Такого продукта нет. <a href="/app/products">Выбрать продукт</a></main>;
  return <ApplyForm key={id ?? 'new'} existing={existing} />;
}

function ApplyForm({ existing }: { existing?: LoanApplication }) {
  const { productId = 'express' } = useParams();
  const [params] = useSearchParams();
  const navigate = useNavigate();
  const { submit, refresh } = useStore();
  const [draftId] = useState(() => existing?.id ?? requestId());
  const [revision] = useState(existing?.draftRevision ?? 0);
  const [draftError, setDraftError] = useState('');
  const { persona, businessAgeMonths } = usePersona();
  // Обороты и то, видит ли банк счёт, — из API (как их видит конвейер), а не из копии расчёта во фронте
  const profile = useCompanyProfile();
  const bankSeesTurnover = profile?.bankSeesTurnover ?? persona.hasStatements;
  const product = productById(existing?.productId ?? productId as ProductId);
  const sources = { manual: 'Manual', bank_offer: 'BankOffer', radar: 'Radar', simulator: 'Simulator', ai_agent: 'AiAgent' } as const;
  const querySource = params.get('source') as LoanApplication['source'];
  const source = existing?.source ?? (Object.hasOwn(sources, querySource) ? querySource : 'manual');
  // Из какой карточки ленты пришёл клиент: связь «карточка → заявка» для воронки пилота
  const card = params.get('card');
  // Клиент открыл форму — «начал заявку»: доходимость «начал → отправил» в метриках пилота (повтор за день сервер схлопнет)
  useEffect(() => sendFeedEvents(persona.company.inn, [{ cardId: `start-${source.replace('_', '')}`, kind: 'START' }]), [persona.company.inn, source]);

  const [step, setStep] = useState(0);
  // Поле может временно выходить за границы, пока клиент печатает: сумму нельзя подменять на каждой цифре
  const [amountInput, setAmountInput] = useState<number | string>(existing?.amount ?? clamp(Number(params.get('amount')) || (persona.demoRequest?.amount ?? product.minAmount), product.minAmount, product.maxAmount));
  const [termInput, setTermInput] = useState<number | string>(existing?.termMonths ?? clamp(Number(params.get('term')) || (persona.demoRequest?.termMonths ?? product.minTerm), product.minTerm, product.maxTerm));
  const enteredAmount = parseCreditValue(amountInput, product.minAmount, product.maxAmount, true);
  const enteredTerm = parseCreditValue(termInput, product.minTerm, product.maxTerm);
  const amountError = enteredAmount === null ? `Введите сумму от ${formatRubShort(product.minAmount)} до ${formatRubShort(product.maxAmount)}, максимум две цифры после запятой` : undefined;
  const termError = enteredTerm === null ? `Введите целое число от ${product.minTerm} до ${product.maxTerm}` : undefined;
  const termsError = amountError ?? termError;
  const amount = enteredAmount ?? 0;
  const term = enteredTerm ?? 0;
  const [purpose, setPurpose] = useState(
    existing?.purpose ?? params.get('purpose') ?? (source === 'radar' ? 'Кассовый разрыв' : persona.demoRequest && product.purposes.includes(persona.demoRequest.purpose) ? persona.demoRequest.purpose : product.purposes[0]),
  );
  const [sending, setSending] = useState(false);
  const [umbrella] = useState(existing?.umbrella ?? (params.get('umbrella') === '1'));
  const [collateral] = useState(existing?.collateral ?? (params.get('collateral') === '1' || product.collateral === 'required'));
  // Заявку с залогом сервер не примет без вида и оценки залога (422)
  const [pledge, setPledge] = useState<PledgeDraft>(() => existing?.pledge ?? pledgeFromParams(params) ?? persona.demoRequest?.pledge ?? {});
  const fullPledge = collateral ? completePledge(pledge) : undefined;
  const pledgeMissing = collateral && !fullPledge;
  // Платёж считает сервер — тот же расчёт, что в калькуляторе; без полной оценки залога он его не примет
  const sim = useSimulation(persona.company.inn, { productId: product.id, amount, termMonths: term, collateral, umbrella, pledge: fullPledge }, step === 0 && !termsError && !pledgeMissing);
  const top = product.maxAmount;
  // Транши: опция клиента. Совет считает сервер по ставке предварительного решения
  const [suggestedPlan, setSuggestedPlan] = useState<PlannedTranche[]>([]);
  const [changedPlan, setChangedPlan] = useState(false);
  const [declineReason, setDeclineReason] = useState('');
  const [confirmedAdvice, setConfirmedAdvice] = useState<TrancheAdviceRecord>();
  const [plan, setPlan] = useState<PlannedTranche[] | null>(existing?.tranches ?? null);
  const [needAllNow, setNeedAllNow] = useState(false);
  const minTranche = Math.max(product.minAmount, amount * 0.1);
  const badPlan = plan ? planProblem(plan, amount, minTranche, term) : null;
  const tranche = useTrancheAdvice(persona.company.inn, product.id, amount, term, purpose, sim.decision?.offer?.rate, badPlan ? null : plan, needAllNow);
  // Согласия — только активным действием клиента (152-ФЗ), без предзаполнения
  const [consents, setConsents] = useState({ bki: false, pd: false, fns: false });
  const [typed, setTyped] = useState(0);

  const choice = adviceRecord(tranche.advice, plan, changedPlan, declineReason);
  const missingReason = choice?.choice === 'DECLINED' && !choice.reason ? 'Укажите, почему выбираете другой вариант' : null;
  const c = persona.company;
  // У ИП реестр — ЕГРИП, номер — ОГРНИП, выручка — из декларации в ФНС (бухотчётность в ГИР БО ИП не сдают)
  const ip = c.form === 'ИП';
  const registry = ip ? 'ЕГРИП' : 'ЕГРЮЛ';
  const autofilled: Array<[string, string, string]> = [
    ['Наименование', c.name, registry],
    [ip ? 'ИНН / ОГРНИП' : 'ИНН / ОГРН', `${c.inn} / ${c.ogrn}`, registry],
    ['Руководитель', c.director, registry],
    ['Основной ОКВЭД', c.okved, registry],
    ['Дата регистрации', `${new Date(c.registeredAt).toLocaleDateString('ru-RU')} (${businessAgeMonths} мес.)`, registry],
    ['Регион', c.region, registry],
    ['Выручка за прошлый год', c.revenueLastYear === undefined ? 'Нет данных' : c.revenueLastYear ? formatRubShort(c.revenueLastYear) : 'нет отчётности', ip ? 'ФНС: декларация ИП' : 'ГИР БО (бухотчётность ФНС)'],
    ['Сотрудников', String(c.employees), 'СФР / отчётность'],
    [
      'Средние поступления в месяц',
      !bankSeesTurnover ? 'нужна выписка из другого банка' : profile ? formatRubShort(profile.averageMonthlyTurnover) : '…',
      bankSeesTurnover ? 'Выписка по счёту в банке' : '—',
    ],
  ];
  // Что банк действительно заполнил сам: поле с источником (обороты клиента другого банка придут только с выпиской)
  const filledByBank = autofilled.filter(([, , src]) => src !== '—');

  async function saveDraft() {
    if (sending || termsError) return;
    setSending(true);
    setDraftError('');
    try {
      await request('PUT', `/companies/${persona.company.inn}/applications/${draftId}/draft?revision=${revision}&source=${sources[source]}`, {
        product: product.id.toUpperCase(), amount, termMonths: term, purpose, collateral, umbrella, collateralType: fullPledge?.type,
        collateralValue: fullPledge?.value, tranches: plan ?? undefined, trancheAdvice: choice, offerId: existing?.offerId ?? params.get('offer'),
      });
      await refresh();
      navigate('/app/applications/' + draftId);
    } catch (e) { setDraftError((e as Error).message); }
    finally { setSending(false); }
  }

  const send = async () => {
    if (sending || termsError) return;
    setSending(true);
    try {
      const id = await submit({
        productId: product.id,
        amount,
        termMonths: term,
        purpose,
        collateral,
        umbrella,
        pledge: fullPledge,
        tranches: plan ?? undefined,
        trancheAdvice: confirmedAdvice,
        offerId: params.get('offer') ?? undefined,
        source,
        consents: { creditBureau: consents.bki, personalData: consents.pd, taxData: consents.fns },
      });
      if (card) sendFeedEvents(persona.company.inn, [{ cardId: card, kind: 'APPLY', applicationId: id }]);
      navigate(`/app/applications/${id}`);
    } catch {
      setSending(false); // текст ошибки покажет общий тост
    }
  };

  return (
    <main className="page" style={{ maxWidth: 860 }}>
      <div className="page-head">
        <Typography.Title tag="h1" view="medium">
          {product.name}
        </Typography.Title>
        <p>
          {source === 'radar' && 'Заявка из радара: сумма уже рассчитана по прогнозу разрыва. '}
          {source === 'bank_offer' && 'Условия из предложения банка подставлены, решение — по свежим данным. '}
          Данные о бизнесе мы заполнили сами — по реестрам и ФНС{bankSeesTurnover ? ', обороты — по выписке счёта' : ''}. Вам осталось выбрать сумму, срок и цель и дать согласия{typed > 0 ? ` (готово: ${Math.min(typed, 4)} из 4)` : ''}.
        </p>
        <details className="why apply-autofilled">
          <summary>Что мы заполнили сами ▾</summary>
          <ul>
            {filledByBank.map(([label, value, src]) => (
              <li key={label}>
                {label}: {value} <span className="muted">— {src}</span>
              </li>
            ))}
          </ul>
        </details>
      </div>

      <ol className="apply-steps" aria-label="Шаги заявки">
        {STEPS.map((s, i) => (
          <li key={s} className={i === step ? 'on' : i < step ? 'done' : ''}>
            <span>{i + 1}</span>
            {s}
          </li>
        ))}
      </ol>

      <div className="card">
        {step === 0 && (
          <div>
            <div className="apply-fields">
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

                onValueChange={value => {
                  setAmountInput(value);
                  setTyped((t) => Math.max(t, 1));
                }}
              />
              {product.minTerm === product.maxTerm ? (
                <div className="calc-fixed">
                  <span>Срок лимита</span>
                  <b>{term} мес.</b>
                  <small>Продлевается автоматически</small>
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
                  onValueChange={value => {
                    setTermInput(value);
                    setTyped((t) => Math.max(t, 2));
                  }}
                />
              )}
            </div>
            <div className="label" style={{ marginBottom: 8 }}>
              Цель
            </div>
            <div className="chips" style={{ marginBottom: 18 }}>
              {[...new Set([purpose, ...product.purposes])].map((p) => (
                <Button
                  key={p}
                  size={32}
                  view={p === purpose ? 'primary' : 'secondary'}
                  aria-pressed={p === purpose}
                  onClick={() => {
                    setPurpose(p);
                    setTyped((t) => Math.max(t, 3));
                  }}
                >
                  {p}
                </Button>
              ))}
            </div>
            {!termsError && <ApplyEstimate sim={sim} amount={amount} term={term} pledgeMissing={pledgeMissing} />}
            {umbrella && <p className="small muted">С поручительством Корпорации МСП.</p>}
            {collateral && <CollateralFields value={pledge} onChange={setPledge} />}
            {canSplit(product.id) && (
              <div className="apply-tranches">
                <fieldset className="loan-behaviour">
                  <legend className="label">Как получить деньги</legend>
                  <label className={plan ? '' : 'on'}>
                    <input type="radio" name="tranches" checked={!plan} onChange={() => { setPlan(null); setChangedPlan(false); }} /> Одной суммой
                  </label>
                  <label className={plan ? 'on' : ''}>
                    <input type="radio" name="tranches" checked={!!plan} disabled={!tranche.advice?.plan.length} onChange={() => {
                      if (!tranche.advice?.plan.length) return;
                      setSuggestedPlan(tranche.advice.plan);
                      setPlan(tranche.advice.plan.map(t => ({ ...t, month: 0 })));
                      setChangedPlan(false);
                    }} /> Частями, под этапы
                  </label>
                  <label className={needAllNow ? 'on' : ''}>
                    <input type="checkbox" checked={needAllNow} onChange={(e) => setNeedAllNow(e.target.checked)} /> Вся сумма нужна сразу
                  </label>
                </fieldset>
                {tranche.advice && <TrancheAdviceCard inn={persona.company.inn} advice={tranche.advice} />}
                {choice?.choice === 'DECLINED' && (
                  <label className="loan-field">
                    <span className="label">Почему выбираете другой вариант</span>
                    <textarea rows={3} maxLength={300} value={declineReason} onChange={e => setDeclineReason(e.target.value)} />
                  </label>
                )}
                {tranche.error && <p className="small muted">{tranche.error}</p>}
                {plan && <TranchePlanEditor plan={plan} onChange={next => { setPlan(next); setChangedPlan(!sameTranchePlan(next, suggestedPlan)); }} amount={amount} purpose={purpose} />}
              </div>
            )}
          </div>
        )}

        {step === 1 && (
          <div>
            <p className="muted small" style={{ marginTop: 0 }}>
              Проверьте данные — их не нужно вводить вручную.
            </p>
            <div className="prefilled">
              {autofilled.map(([label, value, src]) => (
                <div key={label}>
                  <span>
                    {label}
                    {src !== '—' && <span className="badge-auto">{src}</span>}
                  </span>
                  {value}
                </div>
              ))}
            </div>
            {!bankSeesTurnover && (
              <p className="small" style={{ marginTop: 16, color: '#b25e00' }}>
                Вы обслуживаетесь в другом банке, поэтому обороты нам не видны. Заявку можно отправить сейчас — выписку попросим на этапе проверки.
              </p>
            )}
          </div>
        )}

        {step === 2 && (
          <div>
            <Consent id="bki" checked={consents.bki} onChange={(bki) => setConsents({ ...consents, bki })} />
            <Consent id="pdGuarantors" checked={consents.pd} onChange={(pd) => setConsents({ ...consents, pd })} />
            <Consent id="fns" checked={consents.fns} onChange={(fns) => setConsents({ ...consents, fns })} />
            <p className="small muted">Согласие можно отозвать в любой момент — незавершённая заявка тогда отменится. Отправка заявки не обязывает брать кредит.</p>
          </div>
        )}

        <div className="row between" style={{ marginTop: 20 }}>
          <Button view="secondary" size={48} onClick={() => (step === 0 ? navigate(-1) : setStep(step - 1))}>
            Назад
          </Button>
          {step === 0 && <GatedButton view="secondary" size={48} loading={sending} reason={termsError ?? pledgeReason(collateral, pledge) ?? badPlan}
            onClick={() => void saveDraft()}>Сохранить черновик</GatedButton>}
          {draftError && <p role="alert">{draftError}</p>}
          {existing ? null : step < 2 ? (
            <GatedButton view="accent" size={48} reason={step === 0 ? (termsError ?? pledgeReason(collateral, pledge) ?? badPlan ?? missingReason ?? (canSplit(product.id) && !tranche.fresh ? 'Рассчитываем совет по траншам' : null)) : null} onClick={() => { if (step === 0) setConfirmedAdvice(choice); setStep(step + 1); }}>
              Далее
            </GatedButton>
          ) : (
            <GatedButton view="accent" size={48} reason={consentsReason([consents.bki, consents.pd, consents.fns])} loading={sending} onClick={() => void send()}>
              Отправить заявку
            </GatedButton>
          )}
        </div>
      </div>
    </main>
  );
}

/** Предварительные условия под полями: ровно то, что ответил сервер, с суммой, к которой они относятся */
function ApplyEstimate({ sim, amount, term, pledgeMissing }: { sim: ReturnType<typeof useSimulation>; amount: number; term: number; pledgeMissing: boolean }) {
  if (pledgeMissing) return <p className="small muted">Укажите вид и оценку залога — посчитаем платёж.</p>;
  if (sim.rejected) return <p className="small muted">{sim.rejected}</p>;
  if (sim.offline) return <p className="small muted">Платёж сейчас не посчитать — нет связи с сервером банка. Заявку можно отправить.</p>;
  if (!sim.fresh || !sim.decision) return <InlineLoader title="Считаем платёж…" cat={false} />;
  const d = sim.decision;
  if (!d.offer) return <p className="small muted">{d.needsStatement ? 'Платёж посчитаем по выписке.' : 'На этих условиях предложения нет — подробности в калькуляторе.'}</p>;
  const same = d.offer.amount === amount && d.offer.termMonths === term;
  return (
    <div className="apply-estimate" aria-live="polite">
      {!same && (
        <p className="small">
          На {formatRubShort(amount)} предварительно можем предложить {formatRubShort(d.offer.amount)} на {d.offer.termMonths} мес. {counterOfferHint(d)}.
        </p>
      )}
      {d.offer.revolving ? (
        <OverdraftCost cost={d.offer.revolving} />
      ) : (
        <p className="small muted">
          Предварительный платёж: <b>{formatRub(d.offer.monthlyPayment)}</b> в месяц под {formatPercent(d.offer.rate)}; точные условия — после решения.
        </p>
      )}
    </div>
  );
}
