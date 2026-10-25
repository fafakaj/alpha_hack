import { Button } from '@alfalab/core-components/button';
import { Link, useNavigate } from 'react-router-dom';
import { BubbleMIcon } from '@alfalab/icons-glyph/BubbleMIcon';
import { ChartLineAscMIcon } from '@alfalab/icons-glyph/ChartLineAscMIcon';
import { CheckmarkCircleMIcon } from '@alfalab/icons-glyph/CheckmarkCircleMIcon';
import { DocumentMIcon } from '@alfalab/icons-glyph/DocumentMIcon';
import { ExclamationCircleMIcon } from '@alfalab/icons-glyph/ExclamationCircleMIcon';
import { InformationCircleMIcon } from '@alfalab/icons-glyph/InformationCircleMIcon';
import { ShieldMIcon } from '@alfalab/icons-glyph/ShieldMIcon';
import { WalletMIcon } from '@alfalab/icons-glyph/WalletMIcon';
import type { FeedItem, FeedKind } from '../api/client';
import { CashflowChart } from '../components/CashflowChart';
import { IconTile, type GlyphIcon } from '../components/Glyph';
import { AnimatedNumber, useFlip } from '../components/Motion';
import { StatusBadge } from '../components/StatusBadge';
import { formatDate, formatRubShort } from '../domain/money';
import { productById } from '../domain/products';
import { INDUSTRY_LABEL } from '../domain/types';
import { useCompany } from '../state/company';
import { useStore } from '../state/store';

const KIND_ICON: Record<FeedKind, GlyphIcon> = {
  RADAR: ChartLineAscMIcon,
  STATUS: DocumentMIcon,
  OFFER: WalletMIcon,
  PROGRAM: ShieldMIcon,
  NEWS: BubbleMIcon,
  INSIGHT: InformationCircleMIcon,
};

const KIND_LABEL: Record<FeedKind, string> = {
  RADAR: 'Прогноз денег',
  STATUS: 'Ваша заявка',
  OFFER: 'Кредит',
  PROGRAM: 'Господдержка',
  NEWS: 'Новости отрасли',
  INSIGHT: 'Совет',
};

export function Home() {
  const company = useCompany();
  const { forecast, radar, activeOverdraft, businessAgeMonths, feed } = company;
  const c = company.company;
  const { applications } = useStore();
  const navigate = useNavigate();
  const items = feed?.items ?? [];
  const greeting = company.userName.split(' ')[0];
  const gap = forecast?.gap ?? null;
  // Одна правда для шапки, ленты и ассистента: выданный лимит закрывает разрыв, структурный отток кредитом не лечится
  const radarState = !gap ? 'calm' : activeOverdraft && activeOverdraft.amount >= gap.amount ? 'covered' : gap.structural ? 'structural' : 'alert';
  const feedRef = useFlip<HTMLElement>([company.inn, items.map((f) => f.id).join()]);
  const signals = [
    INDUSTRY_LABEL[c.industry].toLowerCase(),
    c.region,
    `${businessAgeMonths} мес. бизнесу`,
    gap ? (gap.structural ? 'расходы выше поступлений' : `разрыв ${formatDate(gap.date.getTime())}`) : 'без разрывов',
    applications.length ? `заявок: ${applications.length}` : 'заявок нет',
  ];

  const open = (item: FeedItem) => {
    company.trackClick(item);
    if (item.action) navigate(item.action.to);
  };

  return (
    <main className="page">
      <section className="home-hero" key={company.inn}>
        <div className="hh-main">
          <span className="hh-hello">Добрый день, {greeting}</span>
          <h1>{c.name}</h1>
          <p>
            {INDUSTRY_LABEL[c.industry]} · {c.region} · {businessAgeMonths} мес. на рынке
          </p>
          <div className="hh-balance">
            <span>{company.bankSeesTurnover ? 'Остаток на счёте' : 'Счёт в другом банке'}</span>
            <b>{company.bankSeesTurnover ? <AnimatedNumber value={company.balanceToday} format={formatRubShort} /> : 'нужна выписка'}</b>
          </div>
        </div>
        <div className={`hh-radar ${radarState}`}>
          <div className="hh-radar-head">
            <IconTile
              icon={radarState === 'alert' || radarState === 'structural' ? ExclamationCircleMIcon : CheckmarkCircleMIcon}
              tone={radarState === 'alert' ? 'accent' : radarState === 'structural' ? 'attention' : 'positive'}
              size={40}
            />
            Прогноз денег на 60 дней
          </div>
          {!company.bankSeesTurnover ? (
            <>
              <b>Прогноза пока нет</b>
              <span>банк не видит обороты: загрузите выписку в заявке — и прогноз появится</span>
            </>
          ) : radarState === 'covered' && gap && activeOverdraft ? (
            <>
              <b>Разрыв закрыт</b>
              <span>
                Минимум −{formatRubShort(gap.amount)} {formatDate(gap.troughDate.getTime())} покрывает овердрафт {activeOverdraft.number} на {formatRubShort(activeOverdraft.amount)}
              </span>
            </>
          ) : radarState === 'structural' && gap ? (
            <>
              <b>−{formatRubShort(gap.amount)}</b>
              <span>расходы стабильно выше поступлений — кредит этот минус не закроет</span>
            </>
          ) : gap ? (
            <>
              <b>−{formatRubShort(gap.amount)}</b>
              <span>
                самый глубокий минус {formatDate(gap.troughDate.getTime())} (в минус — с {formatDate(gap.date.getTime())})
                {gap.recoveryDate ? `, к ${formatDate(gap.recoveryDate.getTime())} вернётся в плюс` : ''}
                {radar ? `. Овердрафт на ${formatRubShort(radar.amount)} уже рассчитан` : ''}
              </span>
            </>
          ) : (
            <>
              <b>Всё спокойно</b>
              <span>поступлений хватает на все платежи</span>
            </>
          )}
          <Link to="/app/simulator" className="hh-link">
            Проверить условия кредита →
          </Link>
        </div>
      </section>

      <div className="grid-2 home-grid">
        <section className="stack" aria-label="Персональная лента" ref={feedRef}>
          <div className="feed-signals" key={company.inn}>
            <h2>Для вас</h2>
            <p>Подобрано по профилю: {signals.join(' · ')}</p>
          </div>
          {feed === null && <p className="muted small">Лента временно недоступна — данные счёта и заявки работают.</p>}
          {items.map((item) => (
            <article key={item.id} data-flip-key={item.id} className={`card feed-card ${item.kind.toLowerCase()}`}>
              <IconTile icon={KIND_ICON[item.kind]} tone={item.kind === 'RADAR' ? 'accent' : 'neutral'} />
              <div>
                <div className="feed-kind">{KIND_LABEL[item.kind]}</div>
                <h4>{item.title}</h4>
                <p>{item.body}</p>
                {(item.action || item.source) && (
                  <div className="row between" style={{ marginTop: 14 }}>
                    {item.source ? <span className="small muted">{item.source}</span> : <span />}
                    {item.action && (
                      <Button view={item.kind === 'RADAR' ? 'accent' : 'secondary'} size={40} onClick={() => open(item)}>
                        {item.action.label}
                      </Button>
                    )}
                  </div>
                )}
                <details className="why">
                  <summary>Почему я это вижу</summary>
                  <ul>
                    {item.why.map((w) => (
                      <li key={w}>{w}</li>
                    ))}
                  </ul>
                </details>
              </div>
            </article>
          ))}
        </section>

        <aside className="stack">
          {forecast && company.bankSeesTurnover && (
            <div className="card">
              <div className="row between">
                <h3>Деньги на счёте</h3>
                <span className="small muted">факт и прогноз</span>
              </div>
              <div style={{ marginTop: 12 }}>
                <CashflowChart data={forecast} />
              </div>
              <p className="small muted" style={{ margin: '8px 0 0' }}>
                Сплошная линия — факт по счёту, пунктир — прогноз банка по сезонности и регулярным платежам. Красная точка с подписью — самый глубокий минус,
                как в шапке. Наведите на график или выберите его и листайте стрелками.
              </p>
            </div>
          )}

          <div className="card">
            <div className="row between">
              <h3>Заявки</h3>
              <Link to="/app/products" className="small">
                Новая заявка
              </Link>
            </div>
            {applications.length === 0 ? (
              <p className="muted small">Пока нет заявок. Подберите продукт или откройте калькулятор.</p>
            ) : (
              <div className="stack" style={{ gap: 10, marginTop: 10 }}>
                {applications.map((a) => (
                  <Link key={a.id} to={`/app/applications/${a.id}`} className="row between" style={{ textDecoration: 'none' }}>
                    <span>
                      <b>{productById(a.productId).name}</b>
                      <br />
                      <span className="small muted">
                        {a.number} · {formatRubShort(a.amount)}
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
              ИНН {c.inn}
              <br />
              {c.okved}
              <br />
              Зарегистрирована {new Date(c.registeredAt).toLocaleDateString('ru-RU')} ({businessAgeMonths} мес.)
            </p>
          </div>
        </aside>
      </div>
    </main>
  );
}
