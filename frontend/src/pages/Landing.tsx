import { BriefcaseMIcon } from '@alfalab/icons-glyph/BriefcaseMIcon';
import { BubbleMIcon } from '@alfalab/icons-glyph/BubbleMIcon';
import { CalculatorMIcon } from '@alfalab/icons-glyph/CalculatorMIcon';
import { ChartLineAscMIcon } from '@alfalab/icons-glyph/ChartLineAscMIcon';
import { ClockMIcon } from '@alfalab/icons-glyph/ClockMIcon';
import { DocumentCheckmarkMIcon } from '@alfalab/icons-glyph/DocumentCheckmarkMIcon';
import { Link, useNavigate } from 'react-router-dom';
import { Logo } from '../components/Brand';
import { CompanyIcon, IconTile, type GlyphIcon } from '../components/Glyph';
import { ArrowIcon } from '../components/Icons';
import { Reveal } from '../components/Motion';
import { PERSONAS } from '../domain/personas';
import { useStore } from '../state/store';
import '../landing.css';

/** Иллюстрация героя: остаток проваливается ниже нуля, овердрафт его закрывает. Линия рисуется один раз при загрузке */
function HeroChart() {
  return (
    <div className="hero-visual" aria-hidden="true">
      <div className="hero-card">
        <div className="hc-head">
          <span>Остаток на счёте</span>
          <b>520 000 ₽</b>
        </div>
        <svg viewBox="0 0 420 200" className="hc-chart">
          <line x1="0" x2="420" y1="120" y2="120" className="zero" />
          <text x="4" y="114" className="zero-label">
            0 ₽
          </text>
          <path className="area-below" d="M228 120 L246 152 L266 168 L288 158 L306 132 L316 120 Z" />
          <path
            className="line"
            d="M0 70 L30 60 L60 78 L90 52 L120 66 L150 48 L180 74 L210 96 L228 120 L246 152 L266 168 L288 158 L306 132 L330 104 L360 92 L390 70 L420 60"
          />
          <path className="line-fixed" d="M210 96 Q246 108 266 104 T330 98" />
          <line x1="150" x2="150" y1="10" y2="190" className="today" />
          <text x="156" y="22" className="today-label">
            сегодня
          </text>
        </svg>
        <div className="hc-note">
          <IconTile icon={ChartLineAscMIcon} tone="accent" size={40} />
          <div>
            <b>Через 16 дней не хватит 373 тыс. ₽</b>
            <span>Овердрафт на 450 тыс. ₽ уже рассчитан — проценты только за дни в минусе</span>
          </div>
        </div>
      </div>
    </div>
  );
}

const STEPS: Array<[string, string]> = [
  ['Видим разрыв заранее', 'Прогноз остатка на 60 дней по оборотам и регулярным платежам.'],
  ['Предлагаем решение', 'В ленте кабинета — овердрафт ровно на разрыв, уже рассчитанный для вас.'],
  ['Вы проверяете условия', 'Калькулятор показывает решение и платёж до подачи заявки.'],
  ['Банк решает за минуты', 'ЕГРЮЛ, отчётность и кредитная история подтягиваются сами.'],
];

const FEATURES: Array<{ icon: GlyphIcon; title: string; text: string }> = [
  { icon: ChartLineAscMIcon, title: 'Прогноз денег', text: 'Остаток на 60 дней вперёд по сезонности и платёжному календарю. Разрыв видно до того, как он случится.' },
  { icon: CalculatorMIcon, title: 'Кредитный калькулятор', text: 'Сумма, срок и платёж с предварительным решением банка. Кредитная история от расчёта не меняется.' },
  { icon: BriefcaseMIcon, title: 'Подбор продукта', text: 'Опишите задачу своими словами — покажем подходящие кредиты и шанс одобрения по каждому.' },
  { icon: ClockMIcon, title: 'Статус заявки', text: 'Каждый этап проверки и что нашёл банк. Если внешний сервис недоступен, заявка ждёт и продолжается сама.' },
  { icon: DocumentCheckmarkMIcon, title: 'Понятное решение', text: 'Почему одобрили или отказали — простым языком и с планом, что сделать дальше.' },
  { icon: BubbleMIcon, title: 'Ассистент', text: 'Отвечает на вопросы о деньгах бизнеса по данным кабинета. Работает на локальной модели — данные не покидают банк.' },
];

const PIPELINE = ['Заявка', 'Проверка данных', 'ЕГРЮЛ, БКИ, обороты', 'Скоринг и политика', 'Решение'];

export function Landing() {
  const navigate = useNavigate();
  const { login } = useStore();
  const enterAs = (id: string) => {
    const p = PERSONAS.find((x) => x.id === id)!;
    login({ personaId: p.id, userName: p.user.name, role: p.user.role });
    navigate('/app');
  };

  return (
    <div className="landing">
      <header className="l-nav">
        <Logo />
        <nav>
          <a href="#how">Как это работает</a>
          <a href="#features">Возможности</a>
          <a href="#bank">Для банка</a>
        </nav>
        <div className="l-nav-cta">
          <Link to="/backoffice" className="l-link">
            Бэк-офис
          </Link>
          <Link to="/start" className="btn red">
            Войти
          </Link>
        </div>
      </header>

      <main>
        <section className="l-wrap">
          <div className="hero">
            <div className="hero-text">
              <h1>Кредит, который приходит вовремя</h1>
              <p className="lead">Банк замечает кассовый разрыв раньше вас и предлагает рассчитанное решение. Заявка — в пару кликов, решение — с понятным объяснением.</p>
              <div className="hero-cta">
                <Link to="/start" className="btn red big">
                  Попробовать
                </Link>
                <a href="#how" className="btn white big">
                  Как это работает
                </a>
              </div>
              <dl className="hero-facts">
                <div>
                  <dt>2 минуты</dt>
                  <dd>до решения по типовой заявке</dd>
                </div>
                <div>
                  <dt>4 поля из 38</dt>
                  <dd>вводит клиент, остальное — из ЕГРЮЛ</dd>
                </div>
                <div>
                  <dt>Без визита</dt>
                  <dd>в офис, звонков и SMS</dd>
                </div>
              </dl>
            </div>
            <HeroChart />
          </div>
        </section>

        <section className="l-wrap l-section" id="how">
          <h2>Как это работает</h2>
          <ol className="l-steps">
            {STEPS.map(([title, text], i) => (
              <Reveal as="li" key={title} delay={i * 60}>
                <span className="l-step-num">{i + 1}</span>
                <h3>{title}</h3>
                <p>{text}</p>
              </Reveal>
            ))}
          </ol>
        </section>

        <section className="l-wrap l-section" id="features">
          <h2>Всё для кредита — в одном кабинете</h2>
          <div className="features">
            {FEATURES.map((f, i) => (
              <Reveal key={f.title} className="feature" delay={(i % 3) * 60}>
                <IconTile icon={f.icon} tone="white" size={48} />
                <h3>{f.title}</h3>
                <p>{f.text}</p>
              </Reveal>
            ))}
          </div>
        </section>

        <section className="l-wrap l-section" id="bank">
          <div className="l-dark">
            <div className="l-dark-head">
              <h2>Для банка — управляемый конвейер</h2>
              <p className="lead">
                Типовые заявки решает движок с версионируемой политикой. Аналитик видит только крупные и нестандартные — с готовой сводкой рисков. Каждое решение
                воспроизводимо: данные, причины и версия политики.
              </p>
            </div>
            <ol className="pipeline">
              {PIPELINE.map((s, i) => (
                <li key={s}>
                  <span>{i + 1}</span>
                  {s}
                </li>
              ))}
            </ol>
            <dl className="bank-stats">
              <div>
                <dt>63 млн ₽</dt>
                <dd>NPV за 3 года в базовом сценарии после налога и платы за капитал</dd>
              </div>
              <div>
                <dt>40% → 25%</dt>
                <dd>доля заявок на ручном разборе</dd>
              </div>
              <div>
                <dt>≈ 50%</dt>
                <dd>эффекта даёт экономия на ручном разборе</dd>
              </div>
              <div>
                <dt>0</dt>
                <dd>потерянных заявок при сбое внешних систем</dd>
              </div>
            </dl>
          </div>
        </section>

        <section className="l-wrap l-section">
          <h2>Почему это важно сейчас</h2>
          <dl className="market">
            <div>
              <dt>6,6 млн</dt>
              <dd>субъектов МСП в реестре, +3,5% за год</dd>
            </div>
            <div>
              <dt>48%</dt>
              <dd>малых бизнесов получали отказ или невыгодные условия</dd>
            </div>
            <div>
              <dt>1,59 млн ₽</dt>
              <dd>средняя запрашиваемая сумма — массовый сегмент для автоматики</dd>
            </div>
            <div>
              <dt>14%</dt>
              <dd>ключевая ставка: маржа тонкая, выигрывают точность и скорость</dd>
            </div>
          </dl>
        </section>

        <section className="l-wrap l-section">
          <h2>Попробуйте как предприниматель</h2>
          <p className="lead section-lead">Демо-компании с синтетическими данными и разными сюжетами — от автоодобрения до отказа с планом.</p>
          <div className="personas">
            {PERSONAS.map((p) => (
              <button key={p.id} className="persona" onClick={() => enterAs(p.id)}>
                <CompanyIcon personaId={p.id} size={48} tone="white" />
                <b>{p.shortName}</b>
                <span>{p.story}</span>
                <span className="go">
                  Войти <ArrowIcon size={16} />
                </span>
              </button>
            ))}
          </div>
          <p className="bank-link">
            Или откройте <Link to="/backoffice">бэк-офис банка</Link> — очередь заявок глазами кредитного аналитика.
          </p>
        </section>
      </main>

      <footer className="l-wrap l-foot">
        <Logo />
        <span>Прототип для Альфа Хак 2026. Все данные синтетические. Не является продуктом АО «Альфа-Банк».</span>
      </footer>
    </div>
  );
}
