import { Button } from '@alfalab/core-components/button';
import { Typography } from '@alfalab/core-components/typography';
import { Link, useNavigate } from 'react-router-dom';
import { usePersona } from '../App';
import { CashflowChart } from '../components/CashflowChart';
import { StatusBadge } from '../components/StatusBadge';
import { buildFeed, type FeedItem } from '../domain/feed';
import { formatDate, formatRubShort } from '../domain/money';
import { productById } from '../domain/products';
import { INDUSTRY_LABEL } from '../domain/types';
import { useStore } from '../state/store';

const KIND_LABEL: Record<FeedItem['kind'], string> = {
  radar: 'Радар денежного потока',
  status: 'Ваша заявка',
  offer: 'Кредит',
  program: 'Господдержка',
  news: 'Новости отрасли',
  insight: 'Совет',
};

export function Home() {
  const { persona, forecast, businessAgeMonths } = usePersona();
  const { applications } = useStore();
  const navigate = useNavigate();
  const feed = buildFeed({ persona, forecast, applications, businessAgeMonths });
  const mine = applications.filter((a) => a.personaId === persona.id);
  const greeting = persona.user.name.split(' ')[0];

  return (
    <main className="page">
      <div className="page-head">
        <Typography.Title tag="h1" view="medium">
          Добрый день, {greeting}
        </Typography.Title>
        <p>
          {persona.company.name} · {INDUSTRY_LABEL[persona.company.industry]} · {persona.company.region}
        </p>
      </div>

      <div className="grid-2">
        <section className="stack" aria-label="Персональная лента">
          {feed.map((item) => (
            <article key={item.id} className={`card feed-card ${item.kind}`}>
              <div className="feed-kind">{KIND_LABEL[item.kind]}</div>
              <h4>{item.title}</h4>
              <p>{item.body}</p>
              {(item.action || item.source) && (
                <div className="row between" style={{ marginTop: 14 }}>
                  {item.source ? <span className="small muted">{item.source}</span> : <span />}
                  {item.action && (
                    <Button view={item.kind === 'radar' ? 'accent' : 'secondary'} size={40} onClick={() => navigate(item.action!.to)}>
                      {item.action.label}
                    </Button>
                  )}
                </div>
              )}
              <details className="why">
                <summary>Почему я это вижу ▾</summary>
                <ul>
                  {item.why.map((w) => (
                    <li key={w}>{w}</li>
                  ))}
                </ul>
              </details>
            </article>
          ))}
        </section>

        <aside className="stack">
          <div className="card">
            <div className="row between">
              <div>
                <div className="label">Остаток на счёте сегодня</div>
                <div className="kpi">{formatRubShort(persona.cash.balanceToday)}</div>
              </div>
              {forecast.gap ? (
                <div style={{ textAlign: 'right' }}>
                  <div className="label">Прогноз разрыва</div>
                  <div className="kpi" style={{ color: 'var(--accent)' }}>
                    −{formatRubShort(forecast.gap.amount)}
                  </div>
                  <div className="small muted">{formatDate(forecast.gap.date.getTime())}</div>
                </div>
              ) : (
                <div style={{ textAlign: 'right' }}>
                  <div className="label">Прогноз на 60 дней</div>
                  <div style={{ color: '#0a8f3a', fontWeight: 600 }}>Разрывов не видно</div>
                </div>
              )}
            </div>
            <div style={{ marginTop: 12 }}>
              <CashflowChart data={forecast} />
            </div>
            <p className="small muted" style={{ margin: '8px 0 0' }}>
              Сплошная линия — факт по выписке, пунктир — прогноз по сезонности и регулярным платежам. Наведите на график, чтобы увидеть платежи.
            </p>
          </div>

          <div className="card">
            <div className="row between">
              <h3>Заявки</h3>
              <Link to="/products" className="small">
                Новая заявка
              </Link>
            </div>
            {mine.length === 0 ? (
              <p className="muted small">Пока нет заявок. Подберите продукт или откройте симулятор.</p>
            ) : (
              <div className="stack" style={{ gap: 10, marginTop: 10 }}>
                {mine.map((a) => (
                  <Link key={a.id} to={`/applications/${a.id}`} className="row between" style={{ textDecoration: 'none' }}>
                    <span>
                      <b>{productById(a.productId).name}</b>
                      <br />
                      <span className="small muted">
                        {a.id} · {formatRubShort(a.amount)}
                      </span>
                    </span>
                    <StatusBadge status={a.status} />
                  </Link>
                ))}
              </div>
            )}
          </div>

          <div className="card small">
            <h3 style={{ fontSize: 16 }}>О компании</h3>
            <p className="muted" style={{ margin: '6px 0 0', lineHeight: 1.6 }}>
              ИНН {persona.company.inn}
              <br />
              {persona.company.okved}
              <br />
              Зарегистрирована {new Date(persona.company.registeredAt).toLocaleDateString('ru-RU')} ({businessAgeMonths} мес.)
            </p>
          </div>
        </aside>
      </div>
    </main>
  );
}
