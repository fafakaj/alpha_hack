import { NavLink, Navigate, Outlet, Route, Routes, useLocation } from 'react-router-dom';
import { PageErrorBoundary } from '../../shared/ui/PageErrorBoundary';
import { AssistantPanel } from '../../shared/ui/AssistantPanel';
import { Logo } from '../../shared/ui/Brand';
import { BanknotesMIcon } from '@alfalab/icons-glyph/BanknotesMIcon';
import { BriefcaseMIcon } from '@alfalab/icons-glyph/BriefcaseMIcon';
import { CalculatorMIcon } from '@alfalab/icons-glyph/CalculatorMIcon';
import { DocumentLinesMIcon } from '@alfalab/icons-glyph/DocumentLinesMIcon';
import { HouseMIcon } from '@alfalab/icons-glyph/HouseMIcon';
import { MagnifierMIcon } from '@alfalab/icons-glyph/MagnifierMIcon';
import { RobotMIcon } from '@alfalab/icons-glyph/RobotMIcon';
import { LogoutIcon } from '../../shared/ui/Icons';
import { useStore } from '../../shared/state/store';
import { usePersona } from '../../shared/state/usePersona';
import { lazy } from 'react';
import { DemoBar } from '../../shared/ui/DemoBar';
import { NotificationBell } from './NotificationBell';
import { ErrorToast, GiftIcon, NavLabel, ProductsGate } from '../../shared/ui/LayoutParts';

const AiAgent = lazy(() => import('./AiAgent').then(module => ({ default: module.AiAgent })));
const ApplicationPage = lazy(() => import('./ApplicationPage').then(module => ({ default: module.ApplicationPage })));
const Applications = lazy(() => import('./Applications').then(module => ({ default: module.Applications })));
const ClientAgents = lazy(() => import('./ClientAgents').then(module => ({ default: module.ClientAgents })));
const Apply = lazy(() => import('./Apply').then(module => ({ default: module.Apply })));
const Home = lazy(() => import('./Home').then(module => ({ default: module.Home })));
const LoanPage = lazy(() => import('./LoanPage').then(module => ({ default: module.LoanPage })));
const Loans = lazy(() => import('./Loans').then(module => ({ default: module.Loans })));
const Offers = lazy(() => import('./Offers').then(module => ({ default: module.Offers })));
const Onboarding = lazy(() => import('./Onboarding').then(module => ({ default: module.Onboarding })));
const Products = lazy(() => import('./Products').then(module => ({ default: module.Products })));
const Simulator = lazy(() => import('./Simulator').then(module => ({ default: module.Simulator })));
const DemoEntry = lazy(() => import('./DemoEntry').then(module => ({ default: module.DemoEntry })));

function CabinetLayout() {
  const store = useStore();
  const { persona } = usePersona();
  const location = useLocation();
  if (!store.session) return <Navigate to="/app/start" state={{ returnTo: location.pathname + location.search + location.hash }} replace />;
  const bell = <NotificationBell key={persona.company.inn} inn={persona.company.inn} />;
  const links = [
    { to: '/app', label: 'Главная', short: 'Главная', icon: <HouseMIcon aria-hidden={true} />, end: true },
    { to: '/app/products', label: 'Подобрать кредит', short: 'Подбор', icon: <MagnifierMIcon aria-hidden={true} /> },
    { to: '/app/ai-agent', label: 'ИИ-ассистент', short: 'ИИ-ассистент', icon: <RobotMIcon aria-hidden={true} />, more: true },
    { to: '/app/simulator', label: 'Калькулятор', short: 'Расчёт', icon: <CalculatorMIcon aria-hidden={true} />, more: true },
    { to: '/app/offers', label: 'Предложения', short: 'Предложения', icon: <GiftIcon />, more: true },
    { to: '/app/applications', label: 'Мои заявки', short: 'Заявки', icon: <DocumentLinesMIcon aria-hidden={true} /> },
    { to: '/app/loans', label: 'Мои кредиты', short: 'Кредиты', icon: <BanknotesMIcon aria-hidden={true} /> },
    { to: '/app/agents', label: 'Агенты', short: 'Агенты', icon: <BriefcaseMIcon aria-hidden={true} />, more: true },
  ];
  return (
    <>
      {import.meta.env.VITE_DEMO === 'true'
        ? <DemoBar>{bell}</DemoBar>
        : <header className="client-notice-bar">{bell}</header>}
      <div className="shell">
        <aside className="sidebar">
          <Logo to="/" />
          <nav>
            {links.map((l) => (
              <NavLink key={l.to} to={l.to} end={l.end} className={l.more ? 'secondary-tab' : undefined}>
                {l.icon}
                <NavLabel full={l.label} short={l.short} />
              </NavLink>
            ))}
            <button type="button" className="more-tab" {...{ popovertarget: 'client-more-links' }}>
              <span aria-hidden="true">•••</span>Ещё
            </button>
            <div key={location.pathname} id="client-more-links" className="more-links" {...{ popover: 'auto' }}>
              {links.filter(l => l.more).map(l => (
                <NavLink key={l.to} to={l.to} onClick={e => e.currentTarget.parentElement?.hidePopover()}>
                  {l.icon}{l.label}
                </NavLink>
              ))}
            </div>
          </nav>
          <div className="sidebar-foot">
            <div className="who">
              <span className="avatar">{store.session.userName.slice(0, 1)}</span>
              <span>
                <b>{store.session.userName}</b>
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
            <PageErrorBoundary key={`${persona.company.inn}:${location.pathname}${location.search}`}>
              <Outlet />
            </PageErrorBoundary>
          </ProductsGate>
        </div>
      </div>
      <AssistantPanel key={`${persona.company.inn}:${location.pathname}`} />
      <ErrorToast />
    </>
  );
}


export function ClientApp() {
  return (
    <Routes>
      <Route path="/app/start" element={<Onboarding />} />
      <Route path="/app/demo/:id" element={<DemoEntry />} />
      <Route path="/app" element={<CabinetLayout />}>
        <Route index element={<Home />} />
        <Route path="products" element={<Products />} />
        <Route path="ai-agent" element={<AiAgent />} />
        <Route path="simulator" element={<Simulator />} />
        <Route path="apply/:productId" element={<Apply />} />
        <Route path="applications" element={<Applications />} />
        <Route path="agents" element={<ClientAgents />} />
        <Route path="applications/:id" element={<ApplicationPage />} />
        <Route path="offers" element={<Offers />} />
        <Route path="loans" element={<Loans />} />
        <Route path="loans/:id" element={<LoanPage />} />
      </Route>
      <Route path="*" element={<Navigate to="/app/" replace />} />
    </Routes>
  );
}
