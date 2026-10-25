import { useEffect, type ReactNode } from 'react';
import { NavLink, Navigate, Outlet, Route, Routes, useLocation, useNavigate } from 'react-router-dom';
import { AssistantPanel } from './components/AssistantPanel';
import { Logo } from './components/Brand';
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
import { Apply } from './pages/Apply';
import { Backoffice } from './pages/Backoffice';
import { BackofficeCard } from './pages/BackofficeCard';
import { BackofficeFeed } from './pages/BackofficeFeed';
import { BackofficeMetrics } from './pages/BackofficeMetrics';
import type { BankOutletContext } from './pages/bankContext';
import { Home } from './pages/Home';
import { Landing } from './pages/Landing';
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
  return (
    <div className="demo-bar">
      <b>Демо</b>
      {store.session && (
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
      <label title="Имитация сбоя внешнего источника: заявка не падает, а ждёт и повторяет запрос">
        <input type="checkbox" checked={store.bkiDown} onChange={(e) => void store.setBkiDown(e.target.checked)} /> БКИ недоступно
      </label>
      {store.bkiDown && <span className="warn">● конвейер повторяет запросы к бюро</span>}
      <span className="spacer" />
      <span className={`api-dot ${store.online ? 'ok' : store.online === false ? 'bad' : ''}`}>{store.online === false ? 'API недоступно' : 'API'}</span>
      <button onClick={() => void store.reset()}>Сбросить данные</button>
    </div>
  );
}

/** Кабинет и бэк-офис рисуются после загрузки каталога продуктов с сервера — копии каталога во фронте нет */
function ProductsGate({ children }: { children: ReactNode }) {
  const products = useProducts();
  if (products.ready) return <>{children}</>;
  return (
    <main className="page">
      <div className="card" role={products.error ? 'alert' : 'status'}>
        {products.error ? (
          <>
            <p style={{ marginTop: 0 }}>Нет связи с сервером банка — каталог продуктов не загрузился.</p>
            <button type="button" className="link-btn" onClick={products.retry}>
              Повторить
            </button>
          </>
        ) : (
          'Загружаем продукты банка…'
        )}
      </div>
    </main>
  );
}

function ErrorToast() {
  const { error, clearError } = useStore();
  if (!error) return null;
  return (
    <div className="toast" role="alert" onClick={clearError}>
      {error}
      <span>×</span>
    </div>
  );
}

function CabinetLayout() {
  const store = useStore();
  const { persona } = usePersona();
  const navigate = useNavigate();
  if (!store.session) return <Navigate to="/start" replace />;
  const links = [
    { to: '/app', label: 'Главная', icon: <HouseMIcon />, end: true },
    { to: '/app/products', label: 'Подобрать кредит', icon: <MagnifierMIcon /> },
    { to: '/app/simulator', label: 'Калькулятор', icon: <CalculatorMIcon /> },
    { to: '/app/applications', label: 'Мои заявки', icon: <DocumentLinesMIcon /> },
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
                <span>{l.label}</span>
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
  const bank = useBankUser();
  useEffect(() => {
    setBankView(true);
    return () => setBankView(false);
  }, [setBankView]);
  const signedIn = bank.name !== null;
  const atQueue = useLocation().pathname.replace(/\/$/, '') === '/backoffice';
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
                <BriefcaseMIcon />
                <span>Очередь заявок</span>
              </NavLink>
            )}
            {signedIn && (
              <>
                <NavLink to="/backoffice/metrics">
                  <ChartLineAscMIcon />
                  <span>Метрики пилота</span>
                </NavLink>
                <NavLink to="/backoffice/feed">
                  <DocumentsLinesMIcon />
                  <span>Лента клиентов</span>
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
                  <small>{bank.isUnderwriter ? 'Кредитный аналитик МСБ' : 'Маркетинг МСБ'}</small>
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
            // Очередь и решения — только аналитику; маркетинг сразу попадает в метрики
            atQueue && !bank.isUnderwriter ? (
              <Navigate to="/backoffice/metrics" replace />
            ) : (
              <ProductsGate>
                <Outlet context={context} />
              </ProductsGate>
            )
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
        <Route path="applications/:id" element={<ApplicationPage />} />
      </Route>
      <Route path="/backoffice" element={<BankLayout />}>
        <Route index element={<Backoffice />} />
        <Route path="metrics" element={<BackofficeMetrics />} />
        <Route path="feed" element={<BackofficeFeed />} />
        <Route path=":id" element={<BackofficeCard />} />
      </Route>
      <Route path="*" element={<Navigate to="/" replace />} />
    </Routes>
  );
}
