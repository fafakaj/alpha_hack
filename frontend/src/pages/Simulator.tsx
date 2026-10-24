import { AnimatedNumber } from '../components/Motion';
import { Button } from '@alfalab/core-components/button';
import { Switch } from '@alfalab/core-components/switch';
import { Typography } from '@alfalab/core-components/typography';
import { useEffect, useState } from 'react';
import { api } from '../api/client';
import { useNavigate, useSearchParams } from 'react-router-dom';
import { usePersona } from '../state/usePersona';
import { Alternatives, DecisionPassport, RiskStats, outcomeTitle } from '../components/DecisionPassport';
import { formatPercent, formatRub, formatRubShort } from '../domain/money';
import { PRODUCTS, productById } from '../domain/products';
import type { Decision, ProductId } from '../domain/types';

function clamp(v: number, lo: number, hi: number) {
  return Math.min(hi, Math.max(lo, v));
}

export function Simulator() {
  const [params] = useSearchParams();
  const navigate = useNavigate();
  const { persona } = usePersona();
  const initialProduct = (params.get('product') as ProductId) || persona.demoRequest.productId;
  const [productId, setProductId] = useState<ProductId>(initialProduct);
  const product = productById(productId);
  const [amount, setAmount] = useState(() => clamp(Number(params.get('amount')) || persona.demoRequest.amount, product.minAmount, product.maxAmount));
  const [term, setTerm] = useState(() => clamp(Number(params.get('term')) || persona.demoRequest.termMonths, product.minTerm, product.maxTerm));
  const [umbrella, setUmbrella] = useState(params.get('umbrella') === '1');
  const [collateral, setCollateral] = useState(product.collateral === 'required');

  const pick = (id: ProductId) => {
    const p = productById(id);
    setProductId(id);
    setAmount((a) => clamp(a, p.minAmount, p.maxAmount));
    setTerm((t) => clamp(t, p.minTerm, p.maxTerm));
    setCollateral(p.collateral === 'required');
  };

  // Решение считает только API — тот же движок, что и конвейер заявки. Пока идёт пересчёт, показываем прошлый ответ
  const [remote, setRemote] = useState<{ key: string; decision: Decision } | null>(null);
  const [offline, setOffline] = useState(false);
  const key = `${persona.company.inn}|${productId}|${amount}|${term}|${collateral}|${umbrella}`;
  useEffect(() => {
    let alive = true;
    const t = window.setTimeout(() => {
      api
        .simulate(persona.company.inn, { productId, amount, termMonths: term, collateral, umbrella })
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
  }, [key, persona.company.inn, productId, amount, term, collateral, umbrella]);
  const fresh = remote?.key === key;
  const decision = remote?.decision;
  const step = product.maxAmount > 30_000_000 ? 1_000_000 : product.maxAmount > 5_000_000 ? 500_000 : 50_000;

  return (
    <main className="page">
      <div className="page-head">
        <Typography.Title tag="h1" view="medium">
          Симулятор «а что если»
        </Typography.Title>
        <p>
          Решение считает тот же движок банка, что и настоящую заявку. Мягкая проверка — на кредитную историю не влияет.{' '}
          <span className="small" style={{ opacity: 0.7 }}>{offline ? '(сервер недоступен — запустите docker compose up)' : fresh ? '✓ рассчитано банком' : 'считаем…'}</span>
        </p>
      </div>

      <div className="grid-2">
        <div className="card">
          <div className="label" style={{ marginBottom: 8 }}>
            Продукт
          </div>
          <div className="chips" style={{ marginBottom: 22 }}>
            {PRODUCTS.map((p) => (
              <Button key={p.id} size={32} view={p.id === productId ? 'primary' : 'secondary'} onClick={() => pick(p.id)}>
                {p.name}
              </Button>
            ))}
          </div>

          <div className="field">
            <div className="row">
              <span className="label">Сумма</span>
              <b>{formatRub(amount)}</b>
            </div>
            <input
              className="range"
              type="range"
              min={product.minAmount}
              max={product.maxAmount}
              step={step}
              value={amount}
              onChange={(e) => setAmount(Number(e.target.value))}
              aria-label="Сумма"
            />
            <div className="row small muted">
              <span>{formatRubShort(product.minAmount)}</span>
              <span>{formatRubShort(product.maxAmount)}</span>
            </div>
          </div>

          <div className="field">
            <div className="row">
              <span className="label">Срок</span>
              <b>{term} мес.</b>
            </div>
            <input
              className="range"
              type="range"
              min={product.minTerm}
              max={product.maxTerm}
              step={product.minTerm === product.maxTerm ? 1 : 6}
              value={term}
              disabled={product.minTerm === product.maxTerm}
              onChange={(e) => setTerm(Number(e.target.value))}
              aria-label="Срок"
            />
          </div>

          <div className="stack" style={{ gap: 12 }}>
            <Switch
              checked={umbrella}
              onChange={(_, { checked }) => setUmbrella(checked)}
              label="Поручительство Корпорации МСП"
              hint="Госпрограмма: покрывает до 50% риска банка"
            />
            <Switch
              checked={collateral}
              disabled={product.collateral !== 'optional'}
              onChange={(_, { checked }) => setCollateral(checked)}
              label="Залог"
              hint={product.collateral === 'required' ? 'Для этого продукта обязателен' : product.collateral === 'none' ? 'Для этого продукта не нужен' : 'Недвижимость, транспорт или оборудование'}
            />
          </div>
        </div>

        {!decision ? (
          <div className="card muted">{offline ? 'Нет связи с сервером банка — решение посчитать нельзя.' : 'Считаем решение…'}</div>
        ) : (
        <div className="stack" style={{ opacity: fresh ? 1 : 0.6, transition: 'opacity .2s' }}>
          <div className={`outcome ${decision.outcome}`} key={decision.outcome}>
            <h3>{outcomeTitle(decision.outcome)}</h3>
            {decision.offer ? (
              <div className="row" style={{ gap: 28, marginTop: 10 }}>
                <span>
                  <span className="label">Сумма</span>
                  <br />
                  <b>
                    <AnimatedNumber value={decision.offer.amount} format={formatRubShort} />
                  </b>
                </span>
                <span>
                  <span className="label">Ставка</span>
                  <br />
                  <b>{formatPercent(decision.offer.rate)}</b>
                </span>
                {productId === 'overdraft' ? (
                  <span>
                    <span className="label">Если весь лимит занят 10 дней</span>
                    <br />
                    <b>
                      <AnimatedNumber value={(decision.offer.amount * decision.offer.rate * 10) / 365} format={formatRub} />
                    </b>
                  </span>
                ) : (
                  <span>
                    <span className="label">Платёж в месяц</span>
                    <br />
                    <b>
                      <AnimatedNumber value={decision.offer.monthlyPayment} format={formatRub} />
                    </b>
                  </span>
                )}
              </div>
            ) : (
              <p className="small" style={{ margin: '6px 0 0' }}>
                Посмотрите, что можно изменить — ниже конкретные шаги.
              </p>
            )}
            {decision.outcome === 'COUNTER_OFFER' && decision.offer && (
              <p className="small" style={{ margin: '10px 0 0' }}>
                Вы просите {formatRubShort(amount)} — на этих условиях поток бизнеса не покрывает платежи с запасом. Проходит {formatRubShort(decision.offer.amount)} на {decision.offer.termMonths} мес.
              </p>
            )}
            <RiskStats decision={decision} />
          </div>

          {decision.alternatives.length > 0 && (
            <div className="card">
              <Alternatives
                decision={decision}
                onPick={(a) => {
                  setAmount(a.offer.amount);
                  setTerm(a.offer.termMonths);
                  setUmbrella(a.umbrella);
                }}
              />
            </div>
          )}

          <div className="card">
            <DecisionPassport decision={decision} compact />
          </div>

          <Button
            view="accent"
            size={56}
            block
            disabled={decision.outcome === 'REJECTED'}
            onClick={() => navigate(`/app/apply/${productId}?amount=${amount}&term=${term}&umbrella=${umbrella ? 1 : 0}&collateral=${collateral ? 1 : 0}&source=simulator`)}
          >
            Подать заявку с этими параметрами
          </Button>
        </div>
        )}
      </div>
    </main>
  );
}
