import { Button } from '@alfalab/core-components/button';
import { useEffect, useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { useBankCashflow, usePersona } from '../../shared/state/usePersona';
import { BubbleMIcon } from '@alfalab/icons-glyph/BubbleMIcon';
import { ChartLineAscMIcon } from '@alfalab/icons-glyph/ChartLineAscMIcon';
import { CheckmarkCircleMIcon } from '@alfalab/icons-glyph/CheckmarkCircleMIcon';
import { DocumentMIcon } from '@alfalab/icons-glyph/DocumentMIcon';
import { ExclamationCircleMIcon } from '@alfalab/icons-glyph/ExclamationCircleMIcon';
import { InformationCircleMIcon } from '@alfalab/icons-glyph/InformationCircleMIcon';
import { ShieldMIcon } from '@alfalab/icons-glyph/ShieldMIcon';
import { WalletMIcon } from '@alfalab/icons-glyph/WalletMIcon';
import { CashflowChart } from '../../shared/ui/CashflowChart';
import { lowestPoint } from '../../shared/domain/cashflow';
import { IconTile, type GlyphIcon } from '../../shared/ui/Glyph';
import { AnimatedNumber, useFlip } from '../../shared/ui/Motion';
import { StatusBadge } from '../../shared/ui/StatusBadge';
import { useFeed, type FeedItem } from '../../shared/domain/feed';
import { formatDate, formatRubShort } from '../../shared/domain/money';
import { isFinalStatus } from '../../shared/domain/status';
import { productById } from '../../shared/domain/products';
import { INDUSTRY_LABEL } from '../../shared/domain/types';
import { WELCOME_KEY, useStore } from '../../shared/state/store';
import { Mascot } from '../../shared/ui/Mascot';
import { HomeOffer } from './Offers';

const KIND_ICON: Record<FeedItem['kind'], GlyphIcon> = {
  radar: ChartLineAscMIcon,
  status: DocumentMIcon,
  offer: WalletMIcon,
  program: ShieldMIcon,
  news: BubbleMIcon,
  insight: InformationCircleMIcon,
};

const KIND_LABEL: Record<FeedItem['kind'], string> = {
  radar: 'Радар денежного потока',
  status: 'Ваша заявка',
  offer: 'Кредит',
  program: 'Господдержка',
  news: 'Новости отрасли',
  insight: 'Совет',
};

export function Home() {
  const { persona, businessAgeMonths } = usePersona();
  const { forecast, balanceToday, activeOverdraft, coverage, error: cashflowError } = useBankCashflow();
  const gap = forecast?.gap ?? null;
  const low = forecast ? lowestPoint(forecast) : null;
  const { applications } = useStore();
  const navigate = useNavigate();
  const mine = applications.filter((a) => a.companyInn === persona.company.inn);
  const active = mine.filter((a) => !isFinalStatus(a.status));
  // Лента собирается на сервере; перечитываем её, когда меняются заявки (статус, новая заявка)
  const [feedOpen, setFeedOpen] = useState(false);
  const feed = useFeed(persona.company.inn, mine.map((a) => a.id + a.status).join(), feedOpen);
  const items = feed.items ?? [];
  const greeting = persona.user.name.split(' ')[0];
  // Одна правда для шапки, ленты и ассистента: выданный лимит закрывает разрыв, структурный отток кредитом не лечится
  const radarState = !forecast
    ? 'loading'
    : !gap
      ? 'calm'
      : coverage?.full
        ? 'covered'
        : gap.structural
          ? 'structural'
          : 'alert';
  const feedRef = useFlip<HTMLDivElement>([persona.id, items.map((f) => f.id).join()]);
  // Первый вход сразу после онбординга: шапка собирается чуть торжественнее, Альфакот машет лапой
  const [welcome] = useState(() => {
    try {
      return sessionStorage.getItem(WELCOME_KEY) === '1';
    } catch {
      return false;
    }
  });
  useEffect(() => {
    try {
      sessionStorage.removeItem(WELCOME_KEY);
    } catch {
      // приватный режим
    }
  }, []);

  return (
    <main className="page">
      <section className={`home-hero ${welcome ? 'welcome' : ''}`} key={persona.id}>
        <div className="hh-main">
          {welcome && <Mascot pose="hello" height={120} className="welcome-cat" />}
          <span className="hh-hello">Добрый день, {greeting}</span>
          <h1>{persona.company.name}</h1>
          <p>
            {INDUSTRY_LABEL[persona.company.industry]} · {persona.company.region} · {businessAgeMonths} мес. на рынке
          </p>
          <div className="hh-balance">
            <span>Остаток на счёте</span>
            <b>
              {balanceToday === null ? '…' : <AnimatedNumber value={balanceToday} format={formatRubShort} />}
            </b>
          </div>
        </div>
        <div className={`hh-radar ${radarState}`}>
          <div className="hh-radar-head">
            <IconTile
              icon={radarState === 'loading' ? InformationCircleMIcon : radarState === 'alert' || radarState === 'structural' ? ExclamationCircleMIcon : CheckmarkCircleMIcon}
              tone={radarState === 'loading' ? 'neutral' : radarState === 'alert' ? 'accent' : radarState === 'structural' ? 'attention' : 'positive'}
              size={40}
            />
            Прогноз денег на 60 дней
          </div>
          {radarState === 'loading' ? (
            <>
              <b>…</b>
              <span>{cashflowError ? 'Прогноз сейчас не загрузить — нет связи с сервером банка' : 'Считаем прогноз по вашему счёту'}</span>
            </>
          ) : radarState === 'covered' && gap && activeOverdraft ? (
            <>
              <b>Разрыв закрыт</b>
              <span>
                Минимум −{formatRubShort(gap.amount)} покроет ваш овердрафт на {formatRubShort(activeOverdraft.amount)}{' '}
                <span style={{ whiteSpace: 'nowrap' }}>({activeOverdraft.number})</span>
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
                в минус с {formatDate(gap.date.getTime())}
                {low && low.date.getTime() !== gap.date.getTime() ? `, худший день ${formatDate(low.date.getTime())}` : ''}
                {gap.recoveryDate ? `, к ${formatDate(gap.recoveryDate.getTime())} вернётся в плюс` : ''}
              </span>
            </>
          ) : (
            <>
              <b>Всё спокойно</b>
              <span>поступлений хватает на все платежи</span>
            </>
          )}
          {/* Ссылка ведёт туда, где у клиента есть следующий шаг: к лимиту, к подбору решения или в калькулятор */}
          {radarState === 'covered' && activeOverdraft ? (
            <Link to="/app/applications" className="hh-link">
              Мой овердрафт →
            </Link>
          ) : radarState === 'structural' ? (
            <Link to="/app/products" className="hh-link">
              Подобрать решение →
            </Link>
          ) : (
            <Link to={gap ? '/app/simulator?product=overdraft' : '/app/simulator'} className="hh-link">
              Проверить условия кредита →
            </Link>
          )}
        </div>
      </section>
      <HomeOffer inn={persona.company.inn} />

      <div className="grid-2">
        <details className="feed-section" onToggle={(event) => setFeedOpen(event.currentTarget.open)}>
          <summary><h2>Интересное</h2></summary>
          <div className="stack" ref={feedRef}>
            {feed.signals.length > 0 && <p className="feed-profile">Подобрано по профилю: {feed.signals.join(' · ')}</p>}
            {feed.notice && (
              <div className="card feed-notice" role="status">
                {feed.notice}
              </div>
            )}
            {feed.items === null && (
              <div className="card feed-empty" role="status">
                {feed.error ? 'Ленту сейчас не загрузить — проверьте связь с сервером. Прогноз и заявки работают.' : 'Собираем ленту под вашу компанию…'}
              </div>
            )}
            {feed.items?.length === 0 && <div className="card feed-empty">Вы скрыли все материалы. Новые появятся, когда изменятся ваши заявки или прогноз.</div>}
            {items.map((item) => (
              <article key={item.id} data-flip-key={item.id} className={`card feed-card ${item.kind}`}>
                <IconTile icon={KIND_ICON[item.kind]} tone={item.kind === 'radar' ? 'accent' : 'neutral'} />
                <div>
                <div className="feed-kind">{KIND_LABEL[item.kind]}</div>
                <h4>{item.title}</h4>
                <p>{item.body}</p>
                {(item.action || item.source) && (
                  <div className="row between" style={{ marginTop: 14 }}>
                    {item.source ? <span className="small muted">{item.source}</span> : <span />}
                    {item.action && (
                      <Button
                        view={item.kind === 'radar' ? 'accent' : 'secondary'}
                        size={40}
                        onClick={() => {
                          feed.click(item);
                          navigate(item.action!.to);
                        }}
                      >
                        {item.action.label}
                      </Button>
                    )}
                  </div>
                )}
                <div className="feed-foot">
                  <details className="why">
                    <summary>Почему я это вижу ▾</summary>
                    <ul>
                      {item.why.map((w) => (
                        <li key={w}>{w}</li>
                      ))}
                    </ul>
                  </details>
                  <button type="button" className="link-btn feed-hide" onClick={() => feed.dismiss(item)} aria-label={`Скрыть: ${item.title}`}>
                    Скрыть
                  </button>
                </div>
                </div>
              </article>
            ))}
          </div>
        </details>

        <aside className="stack">
          <div className="card">
            <div className="row between">
              <h3>Деньги на счёте</h3>
              <span className="small muted">факт и прогноз</span>
            </div>
            <div style={{ marginTop: 12 }}>
              {forecast ? <CashflowChart data={forecast} /> : <div className="chart-placeholder" aria-busy="true" />}
            </div>
          </div>

          <div className="card">
            <div className="row between">
              <h3>Заявки</h3>
              <Link to="/app/products" className="small">
                Новая заявка
              </Link>
            </div>
            {active.length === 0 ? (
              <p className="muted small">Активных заявок нет. Подберите продукт или откройте калькулятор.</p>
            ) : (
              <div className="stack" style={{ gap: 10, marginTop: 10 }}>
                {active.map((a) => (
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
