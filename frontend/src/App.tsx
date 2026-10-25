import { useEffect, useState, type ReactNode } from 'react';
import { NavLink, Navigate, Outlet, Route, Routes, useLocation, useNavigate } from 'react-router-dom';
import { AssistantPanel } from './components/AssistantPanel';
import { Logo } from './components/Brand';
import { BriefcaseMIcon } from '@alfalab/icons-glyph/BriefcaseMIcon';
import { CalculatorMIcon } from '@alfalab/icons-glyph/CalculatorMIcon';
import { ChartLineAscMIcon } from '@alfalab/icons-glyph/ChartLineAscMIcon';
import { DocumentLinesMIcon } from '@alfalab/icons-glyph/DocumentLinesMIcon';
import { ExclamationCircleMIcon } from '@alfalab/icons-glyph/ExclamationCircleMIcon';
import { HouseMIcon } from '@alfalab/icons-glyph/HouseMIcon';
import { MagnifierMIcon } from '@alfalab/icons-glyph/MagnifierMIcon';
import { NavigationNewsMIcon } from '@alfalab/icons-glyph/NavigationNewsMIcon';
import { LogoutIcon, ShieldIcon } from './components/Icons';
import { loadCatalog } from './domain/products';
import { ApplicationPage } from './pages/ApplicationPage';
import { Applications } from './pages/Applications';
import { Apply } from './pages/Apply';
import { Attention } from './pages/Attention';
import { Backoffice } from './pages/Backoffice';
import { BackofficeCard } from './pages/BackofficeCard';
import { FeedContent } from './pages/FeedContent';
import { Home } from './pages/Home';
import { Landing } from './pages/Landing';
import { Metrics } from './pages/Metrics';
import { Onboarding } from './pages/Onboarding';
import { Products } from './pages/Products';
import { Simulator } from './pages/Simulator';
import { CompanyProvider } from './state/company';
import { useBankUser, useStore } from './state/store';
import { BankLogin } from './components/BankLogin';

/** Каталог продуктов и политика приходят из API: пока не загружены, кабинет и бэк-офис ждут */
function CatalogGate({ children }: { children: ReactNode }) {
  const [state, setState] = useState<'loading' | 'ready' | 'error'>('loading');
  const load = () => {
    setState('loading');
    loadCatalog()
      .then(() => setState('ready'))
      .catch(() => setState('error'));
  };
  useEffect(load, []);
  if (state === 'ready') return <>{children}</>;
  return (
    <div className="gate" role="status">
      {state === 'loading' ? (
        <span className="muted">Загружаем условия продуктов…</span>
      ) : (
        <>
          <b>Нет связи с сервером банка</b>
          <span className="muted">Запустите стенд: docker compose up</span>
          <button className="btn red" onClick={load}>
            Повторить
          </button>
        </>
      )}
    </div>
  );
}

/** Панель демо: компания, сбой БКИ, сброс данных, переход в бэк-офис. Сворачивается, чтобы не занимать экран */
function DemoBar() {
  const store = useStore();
  const navigate = useNavigate();
  const bank = useLocation().pathname.startsWith('/backoffice');
  const [open, setOpen] = useState(() => {
    try {
      return localStorage.getItem('alfa-demo-bar') !== 'closed';
    } catch {
      return true;
    }
  });
  const toggle = () => {
    setOpen(!open);
    try {
      localStorage.setItem('alfa-demo-bar', open ? 'closed' : 'open');
    } catch {
      // не важно
    }
  };
  return (
    <div className={`demo-bar ${open ? '' : 'collapsed'}`}>
      <button className="demo-toggle" aria-expanded={open} onClick={toggle}>
        <b>Демо</b> {open ? '▴' : '▾'}
      </button>
      {open && (
        <>
          {store.session && store.demoCompanies.length > 0 && (
            <label>
              Компания:{' '}
              <select value={store.session.inn} onChange={(e) => void store.switchCompany(e.target.value)}>
                {!store.demoCompanies.some((c) => c.inn === store.session!.inn) && <option value={store.session.inn}>{store.session.companyName}</option>}
                {store.demoCompanies.map((c) => (
                  <option key={c.inn} value={c.inn}>
                    {c.shortName}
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
          <label title="Имитация сбоя внешнего источника: заявка не падает, а ждёт и повторяет запрос">
            <input type="checkbox" checked={store.bkiDown} onChange={(e) => void store.setBkiDown(e.target.checked)} /> БКИ недоступно
          </label>
          {store.bkiDown && <span className="warn">● конвейер повторяет запросы к бюро</span>}
          <span className="spacer" />
          <span className={`api-dot ${store.online ? 'ok' : store.online === false ? 'bad' : ''}`}>{store.online === false ? 'API недоступно' : 'API'}</span>
          <button onClick={() => void store.reset()}>Сбросить данные</button>
        </>
      )}
    </div>
  );
}

function ErrorToast() {
  const { error, clearError } = useStore();
  if (!error) return null;
  return (
    <div className="toast" role="alert">
      <span>{error}</span>
      <button className="toast-close" aria-label="Закрыть уведомление" onClick={clearError}>
        ×
      </button>
    </div>
  );
}

function CabinetLayout() {
  const store = useStore();
  const navigate = useNavigate();
  if (!store.session) return <Navigate to="/start" replace />;
  const links = [
    { to: '/app', label: 'Главная', icon: <HouseMIcon />, end: true },
    { to: '/app/products', label: 'Подобрать', icon: <MagnifierMIcon /> },
    { to: '/app/simulator', label: 'Калькулятор', icon: <CalculatorMIcon /> },
    { to: '/app/applications', label: 'Заявки', icon: <DocumentLinesMIcon /> },
  ];
  return (
    <CatalogGate>
      <DemoBar />
      <div className="shell">
        <aside className="sidebar">
          <Logo to="/" />
          <nav aria-label="Разделы кабинета">
            {links.map((l) => (
              <NavLink key={l.to} to={l.to} end={l.end}>
                {l.icon}
                <span>{l.label}</span>
              </NavLink>
            ))}
          </nav>
          <div className="sidebar-foot">
            <div className="who">
              <span className="avatar">{store.session.userName.slice(0, 1)}</span>
              <span>
                <b>{store.session.userName}</b>
                <small>{store.session.companyName}</small>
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
          <CompanyProvider
            fallback={
              <main className="page" role="status">
                <p className="muted">Загружаем данные компании из реестров и счёта…</p>
              </main>
            }
          >
            <Outlet />
            <AssistantPanel />
          </CompanyProvider>
        </div>
      </div>
      <ErrorToast />
    </CatalogGate>
  );
}

function BankLayout() {
  const { setBankView, refresh } = useStore();
  const bank = useBankUser();
  useEffect(() => {
    setBankView(true);
    return () => setBankView(false);
  }, [setBankView]);
  const signedIn = bank.name !== null;
  return (
    <CatalogGate>
      <DemoBar />
      <div className="shell bank">
        <aside className="sidebar dark">
          <Logo to="/" inverted subtitle="бэк-офис банка" />
          {signedIn && (
            <nav aria-label="Разделы бэк-офиса">
              <NavLink to="/backoffice" end>
                <BriefcaseMIcon />
                <span>Очередь</span>
              </NavLink>
              <NavLink to="/backoffice/attention">
                <ExclamationCircleMIcon />
                <span>Требуют внимания</span>
              </NavLink>
              <NavLink to="/backoffice/metrics">
                <ChartLineAscMIcon />
                <span>Метрики пилота</span>
              </NavLink>
              <NavLink to="/backoffice/feed">
                <NavigationNewsMIcon />
                <span>Контент ленты</span>
              </NavLink>
            </nav>
          )}
          {signedIn && (
            <div className="sidebar-foot">
              <div className="who">
                <span className="avatar dark">{bank.name!.replace(/^[^А-ЯA-Z]*/, '').slice(0, 1) || 'А'}</span>
                <span>
                  <b>{bank.name}</b>
                  <small>Кредитный аналитик МСБ</small>
                </span>
              </div>
              <button className="link-btn inverted" onClick={bank.logout}>
                <ShieldIcon size={16} /> Выйти из бэк-офиса
              </button>
            </div>
          )}
        </aside>
        <div className="content">
          {!bank.checked ? null : signedIn ? (
            <Outlet />
          ) : (
            <BankLogin
              onLogin={async (login, password) => {
                await bank.login(login, password);
                await refresh();
              }}
            />
          )}
        </div>
      </div>
      <ErrorToast />
    </CatalogGate>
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
        <Route path="applications/:id" element={<ApplicationPage />} />
      </Route>
      <Route path="/backoffice" element={<BankLayout />}>
        <Route index element={<Backoffice />} />
        <Route path="attention" element={<Attention />} />
        <Route path="metrics" element={<Metrics />} />
        <Route path="feed" element={<FeedContent />} />
        <Route path=":id" element={<BackofficeCard />} />
      </Route>
      <Route path="*" element={<Navigate to="/" replace />} />
    </Routes>
  );
}
