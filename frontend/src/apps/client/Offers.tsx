import { InlineLoader } from '../../shared/ui/Loading';
import { Button } from '@alfalab/core-components/button';
import { Switch } from '@alfalab/core-components/switch';
import { Typography } from '@alfalab/core-components/typography';
import { useEffect, useState } from 'react';
import { Link, useLinkClickHandler, useNavigate } from 'react-router-dom';
import { offersApi, type ClientOffer } from '../../shared/api/offers';
import { usePolled } from '../../shared/ui/LoanBits';
import { DISMISS_REASONS, applyUrl, formatUntil } from '../../shared/domain/offers';
import { formatPercent, formatRub, formatRubShort, monthsWord } from '../../shared/domain/money';
import { useCompanyProfile, usePersona } from '../../shared/state/usePersona';

/** Предложение банка: сумма, ставка, платёж, почему сейчас, до какого числа */
export function OfferCardView({ offer, inn, onChange }: { offer: ClientOffer; inn: string; onChange: () => void }) {
  const navigate = useNavigate();
  const product = offer.product.toLowerCase();
  const simulatorUrl = applyUrl(offer).replace(`/app/apply/${product}?`, `/app/simulator?product=${product}&`);
  const openSimulator = useLinkClickHandler(simulatorUrl);
  const [asking, setAsking] = useState(false);
  const [error, setError] = useState<string | null>(null);
  useEffect(() => {
    if (offer.status === 'SENT') void offersApi.view(inn, offer.id).catch(() => undefined);
  }, [inn, offer.id, offer.status]);
  const dismiss = (reason: string) =>
    offersApi
      .dismiss(inn, offer.id, reason)
      .then(onChange)
      .catch((e: Error) => setError(e.message));
  return (
    <article className="card offer-card">
      <div className="row between">
        <h3>
          {offer.productName}: {formatRubShort(offer.amount)}
        </h3>
        <span className="small muted">до {formatUntil(offer.validUntil)}</span>
      </div>
      <p>
        <b>{offer.why}.</b> {offer.termMonths} {monthsWord(offer.termMonths)} под {formatPercent(offer.rate)}, {offer.renewalLoanId ? "комиссия за лимит" : "платёж"} {formatRub(offer.monthlyPayment)} в месяц.
      </p>
      <ul className="small muted">
        {offer.reasons.map((r) => (
          <li key={r}>{r}</li>
        ))}
        <li>{offer.renewalLoanId ? 'Действующий договор продлится после вашего запроса и одобрения аналитика.' : 'Предварительные условия: решение — после заявки.'}</li>
      </ul>
      {error && (
        <p className="loan-bad" role="alert">
          {error}
        </p>
      )}
      {asking ? (
        <div className="row" role="group" aria-label="Почему неинтересно">
          {DISMISS_REASONS.map((r) => (
            <Button key={r} view="secondary" size={40} onClick={() => void dismiss(r)}>
              {r}
            </Button>
          ))}
          <Button view="secondary" size={40} onClick={() => setAsking(false)}>
            Отмена
          </Button>
        </div>
      ) : (
        <div className="row">
          <Button view="accent" size={48} onClick={() => navigate(offer.renewalLoanId ? `/app/loans/${offer.renewalLoanId}?renewalOffer=${offer.id}#renew-limit` : applyUrl(offer))}>
            {offer.renewalLoanId ? "Продлить действующий лимит" : `Оформить ${formatRubShort(offer.amount)}`}
          </Button>
          <Button view="secondary" size={48} href={simulatorUrl} onClick={openSimulator}>
            Рассчитать условия
          </Button>
          <Button view="secondary" size={48} onClick={() => setAsking(true)}>
            Неинтересно
          </Button>
        </div>
      )}
    </article>
  );
}

/** Блок главной: одно самое важное предложение */
export function HomeOffer({ inn }: { inn: string }) {
  const { data, reload } = usePolled(`offers-${inn}`, () => offersApi.list(inn), 15_000);
  if (!data?.length) return null;
  return (
    <section className="home-offer" aria-label="Для вас одобрено предварительно">
      <div className="row between">
        <h2>Для вас одобрено предварительно</h2>
        {data.length > 1 && (
          <Link className="link" to="/app/offers">
            Все предложения: {data.length}
          </Link>
        )}
      </div>
      <OfferCardView offer={data[0]} inn={inn} onChange={() => void reload()} />
    </section>
  );
}

export function Offers() {
  const { persona } = usePersona();
  const inn = persona.company.inn;
  const profile = useCompanyProfile();
  const { data, error, reload } = usePolled(`offers-${inn}`, () => offersApi.list(inn));
  const [prefs, setPrefs] = useState<{ enabled: boolean; softBureau: boolean } | null>(null);
  const [prefError, setPrefError] = useState<string | null>(null);
  useEffect(() => {
    setPrefs(null);
    let alive = true;
    offersApi
      .preferences(inn)
      .then((p) => alive && setPrefs(p))
      .catch((e: Error) => alive && setPrefError(e.message));
    return () => {
      alive = false;
    };
  }, [inn]);
  const save = (next: { enabled: boolean; softBureau: boolean }) =>
    offersApi
      .setPreferences(inn, next)
      .then((p) => {
        setPrefs(p);
        setPrefError(null);
        void reload();
      })
      .catch((e: Error) => setPrefError(e.message));
  return (
    <main className="page">
      <div className="page-head">
        <Typography.Title tag="h1" view="medium">
          Предложения
        </Typography.Title>
        <p>Считает тот же движок, что решает по заявке. Оформлять не обязательно.</p>
      </div>
      {error && !data && (
        <div className="card" role="alert">
          Предложения не загрузились: {error}
        </div>
      )}
      {!error && !data && <p role="status">Загружаем предложения…</p>}
      <div className="stack">{data?.map((o) => <OfferCardView key={o.id} offer={o} inn={inn} onChange={() => void reload()} />)}</div>
      {data?.length === 0 && (
        <div className="card">
          <p className="muted" style={{ marginTop: 0 }}>
            {prefs?.enabled === false ? 'Вы отключили предложения. Их можно включить в настройках ниже.' : profile?.bankSeesTurnover === false ? 'Банк пока не видит обороты по вашему счёту. Вы можете подать заявку с выпиской.' : 'Сейчас у вас нет действующих предложений. Можно самостоятельно рассчитать условия.'}
          </p>
          <Button view="secondary" size={48} href="/app/simulator">
            Калькулятор
          </Button>
        </div>
      )}
      <section className="card" style={{ marginTop: 16 }}>
        <h3>Настройки</h3>
        {prefs ? (
          <>
            <Switch block reversed checked={prefs.enabled} onChange={(_, { checked }) => void save({ ...prefs, enabled: checked })} label="Получать предложения" hint="Выключите — открытые предложения исчезнут, новых не будет" />
            <Switch
              block
              reversed
              checked={prefs.softBureau}
              onChange={(_, { checked }) => void save({ ...prefs, softBureau: checked })}
              label="Разрешить мягкий запрос в бюро"
              hint="Не виден в кредитной истории. Без него считаем по данным банка и помечаем это"
            />
          </>
        ) : (
          prefError ? <p className="muted">{prefError}</p> : <InlineLoader title="Загружаем настройки…" cat={false} />
        )}
        {prefs && prefError && (
          <p className="loan-bad" role="alert">
            {prefError}
          </p>
        )}
      </section>
    </main>
  );
}
