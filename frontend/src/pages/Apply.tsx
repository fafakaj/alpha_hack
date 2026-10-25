import { Button } from '@alfalab/core-components/button';
import { SliderInput } from '@alfalab/core-components/slider-input';
import { Typography } from '@alfalab/core-components/typography';
import { useState } from 'react';
import { useNavigate, useParams, useSearchParams } from 'react-router-dom';
import { ConsentCheckbox } from '../components/Consent';
import { useCompany } from '../state/company';
import { annuityPayment, formatRub, formatRubShort } from '../domain/money';
import { productById } from '../domain/products';
import type { LoanApplication, ProductId } from '../domain/types';
import { useStore } from '../state/store';

const STEPS = ['Параметры', 'Данные о бизнесе', 'Согласия и отправка'];
const TOTAL_FIELDS = 38;

export function Apply() {
  const { productId = 'express' } = useParams();
  const [params] = useSearchParams();
  const navigate = useNavigate();
  const { submit } = useStore();
  const company = useCompany();
  const { businessAgeMonths } = company;
  const demo = company.demoRequest;
  const product = productById(productId as ProductId);
  const source = (params.get('source') as LoanApplication['source']) || 'manual';

  const clamp = (v: number, lo: number, hi: number) => Math.min(hi, Math.max(lo, v));
  const [step, setStep] = useState(0);
  const [amount, setAmount] = useState(clamp(Number(params.get('amount')) || demo.amount, product.minAmount, product.maxAmount));
  const [term, setTerm] = useState(clamp(Number(params.get('term')) || demo.termMonths, product.minTerm, product.maxTerm));
  const [purpose, setPurpose] = useState(
    params.get('purpose') ?? (source === 'radar' ? 'Кассовый разрыв' : product.purposes.includes(demo.purpose) ? demo.purpose : product.purposes[0]),
  );
  const [sending, setSending] = useState(false);
  const [umbrella] = useState(params.get('umbrella') === '1');
  const [collateral] = useState(params.get('collateral') === '1' || product.collateral === 'required');
  // Оценка залога — от неё зависят лимит (LTV) и ставка; для продукта под залог обязательна
  const [collateralValue, setCollateralValue] = useState<number>(() => Number(params.get('collateralValue')) || demo.collateralValue || Math.round(amount * 1.6));
  // Согласия — только активным действием клиента (152-ФЗ), без предзаполнения
  const [consents, setConsents] = useState({ bki: false, pd: false, fns: false });
  const [typed, setTyped] = useState(0);

  const c = company.company;
  const registry = c.form === 'ИП' ? 'ЕГРИП' : 'ЕГРЮЛ';
  const autofilled: Array<[string, string, string]> = [
    ['Наименование', c.name, registry],
    ['ИНН / ОГРН', `${c.inn} / ${c.ogrn}`, registry],
    ['Руководитель', c.director, registry],
    ['Основной ОКВЭД', c.okved, registry],
    ['Дата регистрации', `${new Date(c.registeredAt).toLocaleDateString('ru-RU')} (${businessAgeMonths} мес.)`, registry],
    ['Регион', c.region, registry],
    ['Сотрудников', String(c.employees), 'СФР / отчётность'],
    [
      'Средние поступления в месяц',
      company.bankSeesTurnover ? formatRubShort(company.averageMonthlyTurnover) : 'нужна выписка из другого банка',
      company.bankSeesTurnover ? 'Счёт в банке' : '—',
    ],
    ['Выручка и отчётность', 'запросим при проверке заявки', c.form === 'ИП' ? 'ФНС: декларация ИП' : 'ГИР БО'],
  ];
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
        collateralValue: collateral ? collateralValue : undefined,
        umbrella,
        source,
        consents: { creditBureau: consents.bki, personalData: consents.pd, taxData: consents.fns },
      });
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
          Из {TOTAL_FIELDS} полей заявки <b>{TOTAL_FIELDS - 4}</b> мы заполнили сами — по реестрам, ФНС и выписке. Вам осталось выбрать сумму, срок и цель и дать согласия{typed > 0 ? ` (готово: ${Math.min(typed, 4)} из 4)` : ''}.
        </p>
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
              <SliderInput
                block
                size={56}
                label="Сумма"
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
                <SliderInput
                  block
                  size={56}
                  label="Срок"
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
            {collateral && (
              <SliderInput
                block
                size={56}
                label="Оценочная стоимость залога"
                value={collateralValue.toLocaleString('ru-RU')}
                sliderValue={collateralValue}
                min={product.minAmount}
                max={product.maxAmount * 2}
                step={product.maxAmount > 30_000_000 ? 1_000_000 : 100_000}
                rightAddons="₽"
                steps={[formatRubShort(product.minAmount), formatRubShort(product.maxAmount * 2)]}
                onChange={(_, { value }) => setCollateralValue(Math.max(0, Number(value) || 0))}
                hint="Рыночная оценка недвижимости, транспорта или оборудования. Банк закажет независимую оценку при проверке"
              />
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
            {!company.bankSeesTurnover && (
              <p className="small" style={{ marginTop: 16, color: '#b25e00' }}>
                Вы обслуживаетесь в другом банке, поэтому обороты нам не видны. Заявку можно отправить сейчас — на этапе проверки попросим выписку за 6 месяцев
                в формате 1С или CSV (выгружается из любого интернет-банка).
              </p>
            )}
          </div>
        )}

        {step === 2 && (
          <div>
            <div className="stack" style={{ gap: 14 }}>
              <ConsentCheckbox kind="bki" checked={consents.bki} onChange={(v) => setConsents({ ...consents, bki: v })} label="Согласие на запрос кредитной истории в бюро кредитных историй" />
              <ConsentCheckbox kind="pd" checked={consents.pd} onChange={(v) => setConsents({ ...consents, pd: v })} label="Согласие на обработку персональных данных руководителя и поручителей (152-ФЗ)" />
              <ConsentCheckbox kind="fns" checked={consents.fns} onChange={(v) => setConsents({ ...consents, fns: v })} label="Согласие на получение сведений из ФНС и бухгалтерской отчётности" />
            </div>
            <p className="small muted">Согласие можно отозвать в любой момент — незавершённая заявка тогда отменится. Отправка заявки не обязывает брать кредит.</p>
          </div>
        )}

        <div className="row between" style={{ marginTop: 20 }}>
          <Button view="secondary" size={48} onClick={() => (step === 0 ? navigate(-1) : setStep(step - 1))}>
            Назад
          </Button>
          {step < 2 ? (
            <Button view="accent" size={48} onClick={() => setStep(step + 1)}>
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
