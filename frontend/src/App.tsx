import { Switch } from '@alfalab/core-components/switch';
import { useEffect, useRef, useState, type ReactNode } from 'react';
import { Link, NavLink, Navigate, Outlet, Route, Routes, useLocation, useNavigate } from 'react-router-dom';
import { AssistantPanel } from './components/AssistantPanel';
import { ConfirmDialog } from './components/ConfirmDialog';
import { Logo } from './components/Brand';
import { api } from './api/client';
import { NoAccess } from './components/Gated';
import { MascotLoader } from './components/MascotLoader';
import { BanknotesMIcon } from '@alfalab/icons-glyph/BanknotesMIcon';
import { BriefcaseMIcon } from '@alfalab/icons-glyph/BriefcaseMIcon';
import { ChartLineAscMIcon } from '@alfalab/icons-glyph/ChartLineAscMIcon';
import { DocumentsLinesMIcon } from '@alfalab/icons-glyph/DocumentsLinesMIcon';
import { CalculatorMIcon } from '@alfalab/icons-glyph/CalculatorMIcon';
import { DocumentLinesMIcon } from '@alfalab/icons-glyph/DocumentLinesMIcon';
import { HouseMIcon } from '@alfalab/icons-glyph/HouseMIcon';
import { MagnifierMIcon } from '@alfalab/icons-glyph/MagnifierMIcon';
import { LogoutIcon, ShieldIcon } from './components/Icons';
import { PERSONAS } from './domain/personas';
import { useProducts } from './domain/products';
import { ApplicationPage } from './pages/ApplicationPage';
import { Applications } from './pages/Applications';
import { ClientAgents, Notifications } from './pages/ClientAgents';
import { Apply } from './pages/Apply';
import { Backoffice } from './pages/Backoffice';
import { BackofficeCard } from './pages/BackofficeCard';
import { BackofficeFeed } from './pages/BackofficeFeed';
import { BackofficeLoan } from './pages/BackofficeLoan';
import { BackofficeLoans } from './pages/BackofficeLoans';
import { BackofficeMetrics } from './pages/BackofficeMetrics';
import type { BankOutletContext } from './pages/bankContext';
import { Home } from './pages/Home';
import { Landing } from './pages/Landing';
import { LoanPage } from './pages/LoanPage';
import { Loans } from './pages/Loans';
import { BackofficeOffers } from './pages/BackofficeOffers';
import { Offers } from './pages/Offers';
import { Onboarding } from './pages/Onboarding';
import { Products } from './pages/Products';
import { Simulator } from './pages/Simulator';
import { useBankUser, useStore } from './state/store';
import { BankLogin } from './components/BankLogin';
import { usePersona } from './state/usePersona';

export { usePersona };

/** Панель демо: сбой БКИ, сброс данных, переход в бэк-офис. Видна в кабинете и бэк-офисе, но не на лендинге */
function DemoBar() {
  const store = useStore();
  const navigate = useNavigate();
  const bank = useLocation().pathname.startsWith('/backoffice');
  // На телефоне панель свёрнута в одну строку: «Демо ▾» и статус API; настройки — по нажатию
  const [open, setOpen] = useState(false);
  const [confirmReset, setConfirmReset] = useState(false);
  return (
    <div className={`demo-bar ${open ? 'open' : ''}`}>
      <b>Демо</b>
      <button type="button" className="demo-toggle" aria-expanded={open} aria-controls="demo-controls" onClick={() => setOpen(!open)}>
        Демо-настройки {open ? '▴' : '▾'}
      </button>
      <div id="demo-controls" className="demo-controls">
        {store.session && (
          // Нативный список: у Select из @alfalab 50.34 axe находит ошибки ARIA (combobox без имени, повтор id подписи)
          <label>
            Компания:{' '}
            <select value={store.personaId} onChange={(e) => store.switchCompany(e.target.value)}>
              {PERSONAS.map((p) => (
                <option key={p.id} value={p.id}>
                  {p.shortName}
                </option>
              ))}
            </select>
          </label>
        )}
        <span className="seg" role="group" aria-label="Роль">
          <button className={bank ? '' : 'on'} onClick={() => navigate(store.session ? '/app' : '/start')}>
            Кабинет клиента
          </button>
          <button className={bank ? 'on' : ''} onClick={() => navigate('/backoffice')}>
            Бэк-офис банка
          </button>
        </span>
        <span title="Имитация сбоя внешнего источника: заявка не падает, а ждёт и повторяет запрос">
          <Switch size={20} colors="inverted" checked={store.bkiDown} onChange={(_, { checked }) => void store.setBkiDown(checked)} label="БКИ недоступно" />
        </span>
        {store.bkiDown && <span className="warn">● конвейер повторяет запросы к бюро</span>}
      </div>
      <span className="spacer" />
      <span className={`api-dot ${store.online ? 'ok' : store.online === false ? 'bad' : ''}`}>{store.online === false ? 'API недоступно' : 'API'}</span>
      <button className="demo-reset" onClick={() => setConfirmReset(true)} aria-haspopup="dialog">
        Сбросить данные
      </button>
      <ConfirmDialog open={confirmReset} title="Сбросить демо-данные?" confirmLabel="Сбросить" onConfirm={() => void store.reset()} onClose={() => setConfirmReset(false)}>
        <p>Все заявки, решения и действия в ленте удалятся, стенд вернётся к начальным данным. Отменить сброс нельзя.</p>
      </ConfirmDialog>
    </div>
  );
}

/** Значка «предложение» в наборе Alfa нет — простой свой */
function GiftIcon() {
  return (
    <svg width="24" height="24" viewBox="0 0 24 24" fill="currentColor" aria-hidden="true">
      <path d="M12 6a3 3 0 1 0-5.6 1.5H4a1 1 0 0 0-1 1V11h8V7.5h2V11h8V8.5a1 1 0 0 0-1-1h-2.4A3 3 0 1 0 12 6ZM4 13v7a1 1 0 0 0 1 1h6v-8H4Zm9 8h6a1 1 0 0 0 1-1v-7h-7v8Z" />
    </svg>
  );
}

/** Подпись пункта меню: полная в боковом меню, короткая — на телефоне, где меню становится строкой иконок */
function NavLabel({ full, short }: { full: string; short: string }) {
  return (
    <>
      <span className="nav-full">{full}</span>
      <span className="nav-short">{short}</span>
    </>
  );
}

/** Кабинет и бэк-офис рисуются после загрузки каталога продуктов с сервера — копии каталога во фронте нет */
function ProductsGate({ children }: { children: ReactNode }) {
  const products = useProducts();
  if (products.ready) return <>{children}</>;
  return (
    <main className="page">
      {products.error ? (
        <div className="card" role="alert">
          <p style={{ marginTop: 0 }}>Нет связи с сервером банка — каталог продуктов не загрузился.</p>
          <button type="button" className="link-btn" onClick={products.retry}>
            Повторить
          </button>
        </div>
      ) : (
        <MascotLoader title="Загружаем продукты банка" />
      )}
    </main>
  );
}

/** Ошибка API: закрывается кнопкой или сама через 8 секунд */
function ErrorToast() {
  const { error, clearError } = useStore();
  // Таймер зависит только от текста ошибки: опрос заявок перерисовывает стор и не должен продлевать показ
  const clear = useRef(clearError);
  clear.current = clearError;
  useEffect(() => {
    if (!error) return;
    const t = window.setTimeout(() => clear.current(), 8000);
    return () => window.clearTimeout(t);
  }, [error]);
  if (!error) return null;
  return (
    <div className="toast" role="alert">
      {error}
      <button type="button" className="toast-close" onClick={clearError} aria-label="Закрыть сообщение">
        ×
      </button>
    </div>
  );
}

function CabinetLayout() {
  const store = useStore();
  const { persona } = usePersona();
  const navigate = useNavigate();
  if (!store.session) return <Navigate to="/start" replace />;
  const links = [
    { to: '/app', label: 'Главная', short: 'Главная', icon: <HouseMIcon aria-hidden={true} />, end: true },
    { to: '/app/products', label: 'Подобрать кредит', short: 'Подбор', icon: <MagnifierMIcon aria-hidden={true} /> },
    { to: '/app/simulator', label: 'Калькулятор', short: 'Расчёт', icon: <CalculatorMIcon aria-hidden={true} /> },
    { to: '/app/offers', label: 'Предложения', short: 'Предложения', icon: <GiftIcon /> },
    { to: '/app/applications', label: 'Мои заявки', short: 'Заявки', icon: <DocumentLinesMIcon aria-hidden={true} /> },
    { to: '/app/loans', label: 'Мои кредиты', short: 'Кредиты', icon: <BanknotesMIcon aria-hidden={true} /> },
    { to: '/app/agents', label: 'Агенты и уведомления', short: 'Агенты', icon: <BriefcaseMIcon aria-hidden={true} /> },
  ];
  return (
    <>
      <DemoBar />
      <div className="shell">
        <aside className="sidebar">
          <Logo to="/" />
          <nav>
            {links.map((l) => (
              <NavLink key={l.to} to={l.to} end={l.end}>
                {l.icon}
                <NavLabel full={l.label} short={l.short} />
              </NavLink>
            ))}
          </nav>
          <div className="sidebar-foot">
            <div className="who">
              <span className="avatar">{persona.user.name.slice(0, 1)}</span>
              <span>
                <b>{persona.user.name}</b>
                <small>{persona.shortName}</small>
              </span>
            </div>
            <button
              className="link-btn"
              onClick={() => {
                store.logout();
                navigate('/');
              }}
            >
              <LogoutIcon size={18} /> Выйти
            </button>
          </div>
        </aside>
        <div className="content">
          <ProductsGate>
            <Outlet />
          </ProductsGate>
        </div>
      </div>
      <AssistantPanel />
      <ErrorToast />
    </>
  );
}

function BankLayout() {
  const { setBankView, refresh } = useStore();
  const navigate = useNavigate();
  const bank = useBankUser();
  useEffect(() => {
    setBankView(true);
    return () => setBankView(false);
  }, [setBankView]);
  const signedIn = bank.name !== null;
  const path = useLocation().pathname.replace(/\/$/, '');
  // Очередь и карточки заявок — аналитику; метрики и лента — всем сотрудникам
  const offersScreen = path === '/backoffice/offers';
  const staffScreen = path === '/backoffice/metrics' || path === '/backoffice/feed';
  // Кому доступен экран: предложения — менеджер и маркетинг, метрики и лента — аналитик и маркетинг, остальное — аналитик
  const allowed = offersScreen ? bank.isManager || bank.isMarketing : staffScreen ? bank.isUnderwriter || bank.isMarketing : bank.isUnderwriter;
  const screen = offersScreen
    ? { what: 'Предложения клиентам', who: 'Менеджер или маркетинг' }
    : staffScreen
      ? { what: path.endsWith('feed') ? 'Лента клиентов' : 'Метрики пилота', who: 'Аналитик или маркетинг' }
      : { what: path === '/backoffice' ? 'Очередь заявок' : path.startsWith('/backoffice/loans') ? 'Кредитный портфель' : 'Карточка заявки', who: 'Кредитный аналитик' };
  const position = bank.isUnderwriter ? 'Кредитный аналитик МСБ' : bank.isManager ? 'Менеджер продаж МСБ' : 'Маркетинг МСБ';
  const context: BankOutletContext = { bank };
  return (
    <>
      <DemoBar />
      <div className="shell bank">
        <aside className="sidebar dark">
          <Logo to="/" inverted subtitle="бэк-офис банка" />
          <nav>
            {(!signedIn || bank.isUnderwriter) && (
              <NavLink to="/backoffice" end>
                <BriefcaseMIcon aria-hidden={true} />
                <NavLabel full="Очередь заявок" short="Очередь" />
              </NavLink>
            )}
            {signedIn && bank.isUnderwriter && (
              <NavLink to="/backoffice/notifications"><NavLabel full="Уведомления" short="Уведомления" /></NavLink>
            )}
            {signedIn && bank.isUnderwriter && (
              <NavLink to="/backoffice/loans">
                <BanknotesMIcon aria-hidden={true} />
                <NavLabel full="Портфель" short="Портфель" />
              </NavLink>
            )}
            {signedIn && (bank.isManager || bank.isMarketing) && (
              <NavLink to="/backoffice/offers">
                <GiftIcon />
                <NavLabel full="Возможности" short="Продажи" />
              </NavLink>
            )}
            {signedIn && (bank.isUnderwriter || bank.isMarketing) && (
              <>
                <NavLink to="/backoffice/metrics">
                  <ChartLineAscMIcon aria-hidden={true} />
                  <NavLabel full="Метрики пилота" short="Метрики" />
                </NavLink>
                <NavLink to="/backoffice/feed">
                  <DocumentsLinesMIcon aria-hidden={true} />
                  <NavLabel full="Лента клиентов" short="Лента" />
                </NavLink>
              </>
            )}
          </nav>
          {signedIn && (
            <div className="sidebar-foot">
              <div className="who">
                <span className="avatar dark">{bank.name!.replace(/^[^А-ЯA-Z]*/, '').slice(0, 1) || 'А'}</span>
                <span>
                  <b>{bank.name}</b>
                  <small>{position}</small>
                </span>
              </div>
              <button className="link-btn" style={{ color: 'rgba(255,255,255,.6)' }} onClick={bank.logout}>
                <ShieldIcon size={16} /> Выйти из бэк-офиса
              </button>
            </div>
          )}
        </aside>
        <div className="content">
          {!bank.checked ? null : signedIn ? (
            !allowed ? (
              <NoAccess what={screen.what} who={screen.who} you={position}>
                {bank.isUnderwriter && <Link to="/backoffice" className="link">Очередь заявок</Link>}
                {(bank.isManager || bank.isMarketing) && <Link to="/backoffice/offers" className="link">Возможности</Link>}
                {!bank.isManager && <Link to="/backoffice/metrics" className="link">Метрики пилота</Link>}
                {!bank.isManager && <Link to="/backoffice/feed" className="link">Лента клиентов</Link>}
              </NoAccess>
            ) : (
              <ProductsGate>
                <Outlet context={context} />
              </ProductsGate>
            )
          ) : (
            <BankLogin
              onLogin={async (login, password) => {
                await bank.login(login, password);
                // Вход ведёт на рабочий экран роли; чужой экран по ссылке — «Нет доступа», а не тихая переадресация
                const { roles, role } = await api.bankMe();
                const mine = roles ?? [role];
                if (path === '/backoffice' && !mine.includes('underwriter')) navigate(mine.includes('manager') ? '/backoffice/offers' : '/backoffice/metrics', { replace: true });
                await refresh();
              }}
            />
          )}
        </div>
      </div>
      <ErrorToast />
    </>
  );
}

export function App() {
  return (
    <Routes>
      <Route path="/" element={<Landing />} />
      <Route path="/start" element={<Onboarding />} />
      <Route path="/app" element={<CabinetLayout />}>
        <Route index element={<Home />} />
        <Route path="products" element={<Products />} />
        <Route path="simulator" element={<Simulator />} />
        <Route path="apply/:productId" element={<Apply />} />
        <Route path="applications" element={<Applications />} />
        <Route path="agents" element={<ClientAgents />} />
        <Route path="applications/:id" element={<ApplicationPage />} />
        <Route path="offers" element={<Offers />} />
        <Route path="loans" element={<Loans />} />
        <Route path="loans/:id" element={<LoanPage />} />
      </Route>
      <Route path="/backoffice" element={<BankLayout />}>
        <Route index element={<Backoffice />} />
        <Route path="metrics" element={<BackofficeMetrics />} />
        <Route path="notifications" element={<main className="page"><Notifications base="/backoffice" /></main>} />
        <Route path="feed" element={<BackofficeFeed />} />
        <Route path="offers" element={<BackofficeOffers />} />
        <Route path="loans" element={<BackofficeLoans />} />
        <Route path="loans/:id" element={<BackofficeLoan />} />
        <Route path=":id" element={<BackofficeCard />} />
      </Route>
      <Route path="*" element={<Navigate to="/" replace />} />
    </Routes>
  );
}
