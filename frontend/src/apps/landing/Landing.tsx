import { useEffect, useRef, useState } from 'react';
import { Logo } from '../../shared/ui/Brand';
import { ArrowIcon, DocIcon, PulseIcon, ShieldIcon, SlidersIcon } from '../../shared/ui/Icons';
import { Mascot, MascotFace } from '../../shared/ui/Mascot';
import { CountUp, Reveal } from '../../shared/ui/Motion';
import { PERSONAS } from '../../shared/domain/personas';
import '../../landing.css';
import { CompanyIcon } from '../../shared/ui/Glyph';
import { Intro } from './Intro';
import { formatRubShort } from '../../shared/domain/money';
import { gapText, limitText, demoStory } from './story';

/** Анимированный график: остаток проваливается ниже нуля, овердрафт «подхватывает» его */
function HeroChart() {
  const ref = useRef<HTMLDivElement>(null);
  const story = demoStory;
  // Параллакс за курсором: карточка и подсказки двигаются на разную глубину
  useEffect(() => {
    const el = ref.current;
    if (!el || window.matchMedia('(prefers-reduced-motion: reduce)').matches || !window.matchMedia('(pointer: fine)').matches) return;
    let frame = 0;
    const onMove = (e: PointerEvent) => {
      cancelAnimationFrame(frame);
      frame = requestAnimationFrame(() => {
        el.style.setProperty('--mx', String(e.clientX / window.innerWidth - 0.5));
        el.style.setProperty('--my', String(e.clientY / window.innerHeight - 0.5));
      });
    };
    window.addEventListener('pointermove', onMove);
    return () => {
      window.removeEventListener('pointermove', onMove);
      cancelAnimationFrame(frame);
    };
  }, []);
  return (
    <div className="hero-visual" aria-hidden="true" ref={ref}>
      <div className="hero-card">
        <span className="hc-glare" />
        <div className="hc-head">
          <span>Остаток на счёте · демо</span>
          <b>{formatRubShort(story.balanceToday)}</b>
        </div>
        <svg viewBox="0 0 420 200" className="hc-chart">
          <defs>
            <linearGradient id="below" x1="0" x2="0" y1="0" y2="1">
              <stop offset="0" stopColor="#ef3124" stopOpacity="0.35" />
              <stop offset="1" stopColor="#ef3124" stopOpacity="0" />
            </linearGradient>
            <linearGradient id="bridge" x1="0" x2="0" y1="0" y2="1">
              <stop offset="0" stopColor="#0cc44d" stopOpacity="0.35" />
              <stop offset="1" stopColor="#0cc44d" stopOpacity="0.02" />
            </linearGradient>
          </defs>
          <line x1="0" x2="420" y1="120" y2="120" className="zero" />
          <text x="4" y="114" className="zero-label">
            0 ₽
          </text>
          <path className="area-below" d="M228 120 L246 152 L266 168 L288 158 L306 132 L316 120 Z" fill="url(#below)" />
          <path
            className="line"
            d="M0 70 L30 60 L60 78 L90 52 L120 66 L150 48 L180 74 L210 96 L228 120 L246 152 L266 168 L288 158 L306 132 L330 104 L360 92 L390 70 L420 60"
          />
          <path className="bridge" d="M210 96 L228 100 L246 104 L266 106 L288 104 L306 100 L330 96 L210 96 Z" fill="url(#bridge)" />
          <path className="line-fixed" d="M210 96 Q246 108 266 104 T330 98" />
          <circle cx="266" cy="168" r="6" className="gap-dot" />
          <line x1="150" x2="150" y1="10" y2="190" className="today" />
          <text x="156" y="22" className="today-label">
            сегодня
          </text>
        </svg>
      </div>
      <div className="note n1">
        <PulseIcon size={18} />
        <div>
          <b>Радар</b>
          <span>{gapText(story)}</span>
        </div>
      </div>
      <div className="note n2">
        <MascotFace size={40} />
        <div>
          <b>Альфакот</b>
          <span>{limitText(story)} — проценты только за дни в минусе</span>
        </div>
      </div>
      <div className="note n3">
        <span className="check">✓</span>
        <div>
          <b>Одобрено за 2 минуты</b>
          <span>Лимит подключён, разрыв закрыт</span>
        </div>
      </div>
    </div>
  );
}

/** Красная полоска прогресса прокрутки над страницей; заодно шапка получает тень, когда страницу прокрутили */
function ScrollProgress() {
  const ref = useRef<HTMLDivElement>(null);
  useEffect(() => {
    const nav = document.querySelector('.l-nav');
    const onScroll = () => {
      const max = document.documentElement.scrollHeight - window.innerHeight;
      ref.current?.style.setProperty('transform', `scaleX(${max > 0 ? window.scrollY / max : 0})`);
      nav?.classList.toggle('scrolled', window.scrollY > 8);
    };
    onScroll();
    window.addEventListener('scroll', onScroll, { passive: true });
    return () => window.removeEventListener('scroll', onScroll);
  }, []);
  return <div className="scroll-progress" ref={ref} aria-hidden="true" />;
}

function Pipeline() {
  const stages = ['Заявка', 'Проверка', 'ЕГРЮЛ · БКИ · обороты', 'Скоринг', 'Решение'];
  return (
    <div className="pipeline" aria-hidden="true">
      <div className="pipe-track">
        {[0, 1, 2, 3].map((i) => (
          <span key={i} className="packet" style={{ animationDelay: `${i * 1.1}s` }} />
        ))}
      </div>
      <div className="pipe-stages">
        {stages.map((s, i) => (
          <div key={s} className="stage" style={{ animationDelay: `${i * 0.9}s` }}>
            <span>{i + 1}</span>
            {s}
          </div>
        ))}
      </div>
    </div>
  );
}

/** Карточки, по которым за курсором бежит голографический блик */
const GLOW = '.tile, .persona, .steps-line li, .stage';

/**
 * Блик за курсором: один обработчик на весь лендинг пишет координаты в CSS-переменные карточки под курсором.
 * Двигается только псевдоэлемент через transform; на сенсорных экранах и при сниженной анимации — выключено
 */
function usePointerGlow() {
  useEffect(() => {
    if (window.matchMedia('(prefers-reduced-motion: reduce)').matches || !window.matchMedia('(pointer: fine)').matches) return;
    let frame = 0;
    const onMove = (e: PointerEvent) => {
      const card = (e.target as Element | null)?.closest?.<HTMLElement>(GLOW);
      if (!card) return;
      cancelAnimationFrame(frame);
      frame = requestAnimationFrame(() => {
        const r = card.getBoundingClientRect();
        card.style.setProperty('--px', `${e.clientX - r.left}px`);
        card.style.setProperty('--py', `${e.clientY - r.top}px`);
        card.style.setProperty('--rx', ((e.clientX - r.left) / r.width - 0.5).toFixed(3));
        card.style.setProperty('--ry', ((e.clientY - r.top) / r.height - 0.5).toFixed(3));
      });
    };
    document.addEventListener('pointermove', onMove, { passive: true });
    return () => {
      document.removeEventListener('pointermove', onMove);
      cancelAnimationFrame(frame);
    };
  }, []);
}

const INTRO_KEY = 'alfa-vovremya-intro-seen';

/** Вступление показываем один раз за сессию браузера; /?intro — показать снова (например, перед демо) */
function useIntro(): [boolean, () => void] {
  const [show, setShow] = useState(() => {
    if (new URLSearchParams(window.location.search).has('intro')) return true;
    try {
      return !sessionStorage.getItem(INTRO_KEY);
    } catch {
      return true;
    }
  });
  const done = () => {
    try {
      sessionStorage.setItem(INTRO_KEY, '1');
    } catch {
      // приватный режим — просто не запоминаем
    }
    setShow(false);
  };
  return [show, done];
}

export function Landing() {
  const [intro, closeIntro] = useIntro();
  usePointerGlow();

  return (
    <div className="landing">
      {intro && <Intro onDone={closeIntro} />}
      <ScrollProgress />
      <header className="l-nav">
        <Logo />
        <nav>
          <a href="#how">Как работает</a>
          <a href="#features">Возможности</a>
          <a href="#bank">Для банка</a>
        </nav>
        <div className="l-nav-cta">
          <a href="/app/" className="btn ghost">Войти</a>
          <a href="/app/start" className="btn red">Стать клиентом</a>
        </div>
      </header>

      <section className="hero">
        <div className="hero-text">
          <span className="eyebrow">
            <span className="dot" /> Кредитный кабинет для малого бизнеса
          </span>
          <h1>
            Кредит, который
            <br />
            приходит <em>вовремя</em>
          </h1>
          <p className="lead">
            Мы видим кассовый разрыв по денежному потоку раньше, чем он случится, и предлагаем решение до того, как бизнесу придётся его искать. Заявка — в пару
            кликов, решение — с понятным объяснением.
          </p>
          <div className="hero-cta">
            <a href="/app/start" className="btn red big">
              Попробовать как предприниматель <ArrowIcon size={20} />
            </a>
            <a href="/agent/" className="btn ghost big">
              Кабинет агента
            </a>
          </div>
          <div className="hero-stats">
            <div>
              <b>
                <CountUp to={2} /> мин
              </b>
              <span>до решения по типовой заявке</span>
            </div>
            <div>
              <b>
                <CountUp to={4} /> поля
              </b>
              <span>вводит клиент — остальное банк берёт из ЕГРЮЛ, ФНС и выписки</span>
            </div>
            <div>
              <b>
                <CountUp to={0} />
              </b>
              <span>визитов в офис, звонков и SMS</span>
            </div>
          </div>
        </div>
        <HeroChart />
      </section>

      <div className="marquee" aria-hidden="true">
        <div className="marquee-track">
          {Array.from({ length: 2 }).map((_, k) => (
            <span key={k}>
              Радар кассового разрыва ✦ Симулятор «а что если» ✦ Паспорт решения ✦ Трекер «как у доставки» ✦ ИИ-ассистент Альфакот на open-weights модели ✦ Бэк-офис
              андеррайтера ✦ Конвейер, который не теряет заявки ✦{' '}
            </span>
          ))}
        </div>
      </div>

      <section className="l-section" id="how">
        <Reveal>
          <h2>
            От потребности до денег — <em>без длинной анкеты</em>: данные о бизнесе банк берёт сам
          </h2>
        </Reveal>
        <Reveal as="ol" className="steps-line">
          {[
            ['Радар замечает', 'По выписке и регулярным платежам строим прогноз остатка на 60 дней и видим провал заранее.'],
            ['Банк предлагает', 'В персональной ленте — овердрафт ровно на разрыв, уже рассчитанный для вашего бизнеса.'],
            ['Вы проверяете условия', 'Симулятор показывает исход и платёж до подачи, без запроса в кредитную историю.'],
            ['Конвейер решает', 'ЕГРЮЛ, бухотчётность, БКИ, скоринг — за минуты. Решение с причинами и планом.'],
          ].map(([title, text], i) => (
            <Reveal as="li" key={title} delay={i * 120}>
              <span className="num">{String(i + 1).padStart(2, '0')}</span>
              <h3>{title}</h3>
              <p>{text}</p>
            </Reveal>
          ))}
        </Reveal>
      </section>

      <section className="l-section" id="features">
        <Reveal>
          <h2>Всё, что нужно предпринимателю, — в одном кабинете</h2>
        </Reveal>
        <div className="bento">
          <Reveal className="tile wide red-tile" from="zoom">
            <PulseIcon size={28} />
            <h3>Радар денежного потока</h3>
            <p>Прогноз по сезонности, дню недели и платёжному календарю. Предложение появляется в ленте до того, как деньги закончились.</p>
            <div className="mini-bars" aria-hidden="true">
              {[60, 72, 55, 80, 66, 40, 22, 12, 30, 58, 70, 76].map((h, i) => (
                <span key={i} style={{ height: `${h}%`, animationDelay: `${i * 80}ms` }} className={h < 35 ? 'low' : ''} />
              ))}
            </div>
          </Reveal>
          <Reveal className="tile" delay={100} from="zoom">
            <SlidersIcon size={28} />
            <h3>Симулятор «а что если»</h3>
            <p>Двигайте сумму и срок — исход, лимит и платёж меняются сразу. Тот же движок, что решает по заявке.</p>
            <div className="mini-slider" aria-hidden="true">
              <span />
            </div>
          </Reveal>
          <Reveal className="tile" delay={150} from="zoom">
            <DocIcon size={28} />
            <h3>Паспорт решения</h3>
            <p>Почему одобрили или отказали — человеческим языком, с конкретным планом, что сделать.</p>
            <div className="chips-demo">
              <span className="plus">+ стабильные обороты</span>
              <span className="minus">− нагрузка 31%</span>
              <span className="plus">+ 3 года бизнесу</span>
            </div>
          </Reveal>
          <Reveal className="tile cat-tile" delay={200} from="zoom">
            <span className="cat-stage" aria-hidden="true">
              <span className="cat-bubble">Мур! Спросите про деньги бизнеса</span>
              <Mascot pose="hello" height={150} />
            </span>
            <h3>Альфакот, ИИ‑ассистент</h3>
            <p>Локальная модель с открытыми весами отвечает от лица Альфакота по данным кабинета и предлагает действия. Ничего не отправляет без вас.</p>
          </Reveal>
          <Reveal className="tile dark-tile" delay={250} from="zoom">
            <ShieldIcon size={28} />
            <h3>Трекер заявки «как у доставки»</h3>
            <p>Видно, на каком этапе заявка и что нужно от вас. Если бюро кредитных историй не отвечает — заявка ждёт и продолжается сама.</p>
            <div className="track-demo" aria-hidden="true">
              {['Отправлена', 'Проверка', 'Сведения', 'Условия', 'Решение'].map((s, i) => (
                <span key={s} style={{ animationDelay: `${i * 0.6}s` }}>
                  {s}
                </span>
              ))}
            </div>
          </Reveal>
        </div>
      </section>

      <section className="l-dark" id="bank">
        <span className="l-dark-glow" aria-hidden="true" />
        <span className="l-dark-grid" aria-hidden="true" />
        <div className="l-section">
          <Reveal>
            <span className="eyebrow light">Для банка</span>
            <h2>
              Управляемый конвейер, а не <em>очередь писем</em>
            </h2>
            <p className="lead light">
              Типовые заявки решает движок с версионируемой политикой, аналитик видит только крупные и «серые» — с готовой сводкой рисков. Каждое решение
              воспроизводимо: снимок данных, причины и версия политики.
            </p>
          </Reveal>
          <Pipeline />
          <div className="bank-stats">
            <Reveal>
              <b>
                <CountUp to={40.3} decimals={1} /> млн ₽
              </b>
              <span>NPV за 3 года: базовый сценарий после налога и платы за капитал</span>
            </Reveal>
            <Reveal delay={100}>
              <b>
                ≈ <CountUp to={63} />%
              </b>
              <span>эффекта 3-го года — экономия на ручном разборе: главная гипотеза, меряем её первой в пилоте</span>
            </Reveal>
            <Reveal delay={200}>
              <b>
                40% → <CountUp to={25} />%
              </b>
              <span>доля заявок на ручном разборе</span>
            </Reveal>
            <Reveal delay={300}>
              <b>
                <CountUp to={0} />
              </b>
              <span>потерянных заявок при сбое внешних систем</span>
            </Reveal>
          </div>
        </div>
      </section>

      <section className="l-section">
        <Reveal>
          <h2>Почему это важно сейчас</h2>
        </Reveal>
        <div className="market">
          <Reveal from="left">
            <b>
              <CountUp to={6.6} decimals={1} /> млн
            </b>
            <span>субъектов МСП в реестре, +3,5% за год</span>
          </Reveal>
          <Reveal from="left" delay={100}>
            <b>
              <CountUp to={48} />%
            </b>
            <span>малых бизнесов получали отказ или невыгодные условия</span>
          </Reveal>
          <Reveal from="left" delay={200}>
            <b>
              <CountUp to={1.59} decimals={2} /> млн ₽
            </b>
            <span>средняя запрашиваемая сумма — массовый сегмент для автоматики</span>
          </Reveal>
          <Reveal from="left" delay={300}>
            <b>
              <CountUp to={14} />%
            </b>
            <span>ключевая ставка: маржа тонкая, выигрывает точность и скорость</span>
          </Reveal>
        </div>
      </section>

      {import.meta.env.VITE_DEMO === 'true' && <section className="l-section try">
        <Reveal>
          <h2>Зайдите как один из наших предпринимателей</h2>
          <p className="lead">Синтетические компании с разными сюжетами: от автоодобрения до отказа с планом.</p>
        </Reveal>
        <div className="personas">
          {PERSONAS.map((p, i) => (
            <Reveal key={p.id} delay={i * 80}>
              <button className="persona" onClick={() => window.location.assign('/app/demo/' + p.id)}>
                <CompanyIcon personaId={p.id} size={48} />
                <b>{p.shortName}</b>
                <span>{p.story}</span>
                <span className="go">
                  Войти <ArrowIcon size={16} />
                </span>
              </button>
            </Reveal>
          ))}
        </div>
      </section>}

      <footer className="l-foot">
        <Reveal className="foot-cat" from="up">
          <Mascot pose="hello" height={96} />
        </Reveal>
        <Logo />
        <span>Прототип для Альфа Хак 2026. Все данные синтетические. Не является продуктом АО «Альфа-Банк».</span>
      </footer>
    </div>
  );
}
