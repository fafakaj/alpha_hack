import { Button } from '@alfalab/core-components/button';
import { LabeledSlider } from '../components/LabeledSlider';
import { Typography } from '@alfalab/core-components/typography';
import { useEffect, useState } from 'react';
import { useNavigate, useParams, useSearchParams } from 'react-router-dom';
import { useCompanyProfile, usePersona } from '../state/usePersona';
import { annuityPayment, formatRub, formatRubShort } from '../domain/money';
import { productById } from '../domain/products';
import type { LoanApplication, ProductId } from '../domain/types';
import { useStore } from '../state/store';
import { sendFeedEvents } from '../domain/feed';
import { CollateralFields, completePledge, pledgeFromParams, type PledgeDraft } from '../components/CollateralFields';
import { Consent } from '../components/Consent';

const STEPS = ['Параметры', 'Данные о бизнесе', 'Согласия и отправка'];

export function Apply() {
  const { productId = 'express' } = useParams();
  const [params] = useSearchParams();
  const navigate = useNavigate();
  const { submit } = useStore();
  const { persona, businessAgeMonths } = usePersona();
  // Обороты и то, видит ли банк счёт, — из API (как их видит конвейер), а не из копии расчёта во фронте
  const profile = useCompanyProfile();
  const bankSeesTurnover = profile?.bankSeesTurnover ?? persona.hasStatements;
  const product = productById(productId as ProductId);
  const source = (params.get('source') as LoanApplication['source']) || 'manual';
  // Из какой карточки ленты пришёл клиент: связь «карточка → заявка» для воронки пилота
  const card = params.get('card');
  // Клиент открыл форму — «начал заявку»: доходимость «начал → отправил» в метриках пилота (повтор за день сервер схлопнет)
  useEffect(() => sendFeedEvents(persona.company.inn, [{ cardId: `start-${source}`, kind: 'START' }]), [persona.company.inn, source]);

  const clamp = (v: number, lo: number, hi: number) => Math.min(hi, Math.max(lo, v));
  const [step, setStep] = useState(0);
  const [amount, setAmount] = useState(clamp(Number(params.get('amount')) || persona.demoRequest.amount, product.minAmount, product.maxAmount));
  const [term, setTerm] = useState(clamp(Number(params.get('term')) || persona.demoRequest.termMonths, product.minTerm, product.maxTerm));
  const [purpose, setPurpose] = useState(
    params.get('purpose') ?? (source === 'radar' ? 'Кассовый разрыв' : product.purposes.includes(persona.demoRequest.purpose) ? persona.demoRequest.purpose : product.purposes[0]),
  );
  const [sending, setSending] = useState(false);
  const [umbrella] = useState(params.get('umbrella') === '1');
  const [collateral] = useState(params.get('collateral') === '1' || product.collateral === 'required');
  // Заявку с залогом сервер не примет без вида и оценки залога (422)
  const [pledge, setPledge] = useState<PledgeDraft>(() => pledgeFromParams(params) ?? persona.demoRequest.pledge ?? {});
  const fullPledge = collateral ? completePledge(pledge) : undefined;
  const pledgeMissing = collateral && !fullPledge;
  // Согласия — только активным действием клиента (152-ФЗ), без предзаполнения
  const [consents, setConsents] = useState({ bki: false, pd: false, fns: false });
  const [typed, setTyped] = useState(0);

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
    ['Выручка за прошлый год', c.revenueLastYear ? formatRubShort(c.revenueLastYear) : 'нет отчётности', ip ? 'ФНС: декларация ИП' : 'ГИР БО (бухотчётность ФНС)'],
    ['Сотрудников', String(c.employees), 'СФР / отчётность'],
    [
      'Средние поступления в месяц',
      !bankSeesTurnover ? 'нужна выписка из другого банка' : profile ? formatRubShort(profile.averageMonthlyTurnover) : '…',
      bankSeesTurnover ? 'Выписка по счёту в банке' : '—',
    ],
  ];
  // Что банк действительно заполнил сам: поле с источником (обороты клиента другого банка придут только с выпиской)
  const filledByBank = autofilled.filter(([, , src]) => src !== '—');
  const allConsents = consents.bki && consents.pd && consents.fns;

  const send = async () => {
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
                valueText={formatRub(amount)}
                value={amount.toLocaleString('ru-RU')}
                sliderValue={amount}
                min={product.minAmount}
                max={product.maxAmount}
                step={product.maxAmount > 30_000_000 ? 1_000_000 : 50_000}
                rightAddons="₽"
                steps={[formatRubShort(product.minAmount), formatRubShort(product.maxAmount)]}
                onChange={(_, { value }) => {
                  setAmount(clamp(Number(value) || product.minAmount, product.minAmount, product.maxAmount));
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
                  value={term}
                  sliderValue={term}
                  min={product.minTerm}
                  max={product.maxTerm}
                  step={6}
                  rightAddons="мес."
                  steps={[`${product.minTerm} мес.`, `${product.maxTerm} мес.`]}
                  onChange={(_, { value }) => {
                    setTerm(clamp(Number(value) || product.minTerm, product.minTerm, product.maxTerm));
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
            <p className="small muted">
              {product.id === 'overdraft' ? (
                <>
                  Проценты начисляются только за дни в минусе: если весь лимит занят 10 дней — около{' '}
                  <b>{formatRub((amount * product.baseRate * 10) / 365)}</b>.
                </>
              ) : (
                <>
                  Ориентировочный платёж: <b>{formatRub(annuityPayment(amount, product.baseRate, term))}</b> в месяц (по базовой ставке; точные условия —
                  после решения).
                </>
              )}
              {umbrella && ' С поручительством Корпорации МСП.'}
            </p>
            {collateral && <CollateralFields value={pledge} onChange={setPledge} />}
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
          {step < 2 ? (
            <Button view="accent" size={48} disabled={step === 0 && pledgeMissing} onClick={() => setStep(step + 1)}>
              Далее
            </Button>
          ) : (
            <Button view="accent" size={48} disabled={!allConsents || sending} loading={sending} onClick={() => void send()}>
              Отправить заявку
            </Button>
          )}
        </div>
      </div>
    </main>
  );
}
