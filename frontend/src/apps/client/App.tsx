import { Suspense, lazy, useEffect } from 'react';
import { NavLink, Navigate, Outlet, Route, Routes, useLocation } from 'react-router-dom';
import { BanknotesMIcon } from '@alfalab/icons-glyph/BanknotesMIcon';
import { BriefcaseMIcon } from '@alfalab/icons-glyph/BriefcaseMIcon';
import { CalculatorMIcon } from '@alfalab/icons-glyph/CalculatorMIcon';
import { DocumentLinesMIcon } from '@alfalab/icons-glyph/DocumentLinesMIcon';
import { HouseMIcon } from '@alfalab/icons-glyph/HouseMIcon';
import { MagnifierMIcon } from '@alfalab/icons-glyph/MagnifierMIcon';
import { PERSONAS } from '../../shared/domain/personas';
import { Logo } from '../../shared/ui/Brand';
import { ErrorToast, GiftIcon, NavLabel, ProductsGate } from '../../shared/ui/Chrome';
import { DemoBar, bankUrl } from '../../shared/ui/DemoBar';
import { MascotLoader } from '../../shared/ui/MascotLoader';
import { LogoutIcon } from '../../shared/ui/Icons';
import { AssistantPanel } from './components/AssistantPanel';
import { Home } from './pages/Home';
import { useStore } from './state/store';
import { usePersona } from './state/usePersona';

// Экраны грузятся по переходу: первый экран не ждёт остальные (J4-R3)
const ApplicationPage = lazy(() => import('./pages/ApplicationPage').then((m) => ({ default: m.ApplicationPage })));
const Applications = lazy(() => import('./pages/Applications').then((m) => ({ default: m.Applications })));
const Apply = lazy(() => import('./pages/Apply').then((m) => ({ default: m.Apply })));
const ClientAgents = lazy(() => import('./pages/ClientAgents').then((m) => ({ default: m.ClientAgents })));
const LoanPage = lazy(() => import('./pages/LoanPage').then((m) => ({ default: m.LoanPage })));
const Loans = lazy(() => import('./pages/Loans').then((m) => ({ default: m.Loans })));
const Offers = lazy(() => import('./pages/Offers').then((m) => ({ default: m.Offers })));
const Onboarding = lazy(() => import('./pages/Onboarding').then((m) => ({ default: m.Onboarding })));
const Products = lazy(() => import('./pages/Products').then((m) => ({ default: m.Products })));
const Simulator = lazy(() => import('./pages/Simulator').then((m) => ({ default: m.Simulator })));

/** Демо клиента: сменить компанию и перейти на вход банка. Сброс и сбои источников — у банка, под ролью сотрудника (J11-R6) */
function ClientDemo() {
  const store = useStore();
  return (
    <DemoBar online={store.online}>
      {/* Нативный список: у Select из @alfalab 50.34 axe находит ошибки ARIA (combobox без имени, повтор id подписи) */}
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
      <a href="/agent/">Кабинет агента</a>
      <a href={bankUrl()}>Бэк-офис банка</a>
    </DemoBar>
  );
}

function CabinetLayout() {
  const store = useStore();
  const { persona } = usePersona();
  const { pathname, search } = useLocation();
  // Без входа — на вход своего приложения, потом обратно туда, куда шли (J4-R5)
  if (!store.session) return <Navigate to={`/app/start?return=${encodeURIComponent(pathname + search)}`} replace />;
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
      <ClientDemo />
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
                window.location.assign('/');
              }}
            >
              <LogoutIcon size={18} /> Выйти
            </button>
          </div>
        </aside>
        <div className="content">
          <ProductsGate>
            <Suspense fallback={<MascotLoader title="Открываем экран" />}>
              <Outlet />
            </Suspense>
          </ProductsGate>
        </div>
      </div>
      <AssistantPanel />
      <ErrorToast error={store.error} clearError={store.clearError} />
    </>
  );
}

/** Вход с лендинга «как предприниматель»: /app/start?as=coffee */
function EnterAs({ id }: { id: string }) {
  const { session, switchCompany } = useStore();
  useEffect(() => switchCompany(id), [id]); // eslint-disable-line react-hooks/exhaustive-deps
  return session?.personaId === id ? <Navigate to="/app" replace /> : null;
}

function Start() {
  const as = new URLSearchParams(useLocation().search).get('as');
  return as && PERSONAS.some((p) => p.id === as) ? <EnterAs id={as} /> : <Onboarding />;
}

export function App() {
  return (
    <Routes>
      <Route path="/app/start" element={<Suspense fallback={null}><Start /></Suspense>} />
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
      <Route path="*" element={<Navigate to="/app" replace />} />
    </Routes>
  );
}
