import { Link, NavLink, Navigate, Outlet, Route, Routes, useLocation } from 'react-router-dom';
import { Logo } from '../../shared/ui/Brand';
import { NoAccess } from '../../shared/access/Gated';
import { BanknotesMIcon } from '@alfalab/icons-glyph/BanknotesMIcon';
import { BellMIcon } from '@alfalab/icons-glyph/BellMIcon';
import { BriefcaseMIcon } from '@alfalab/icons-glyph/BriefcaseMIcon';
import { ChartLineAscMIcon } from '@alfalab/icons-glyph/ChartLineAscMIcon';
import { DocumentsLinesMIcon } from '@alfalab/icons-glyph/DocumentsLinesMIcon';
import { UsersMIcon } from '@alfalab/icons-glyph/UsersMIcon';
import { ShieldIcon } from '../../shared/ui/Icons';
import { useBankUser, useStore } from '../../shared/state/store';
import { BankLogin, rememberDemoLogin } from '../../shared/ui/BankLogin';
import { lazy } from 'react';
import { DemoBar } from '../../shared/ui/DemoBar';
import { ErrorToast, GiftIcon, NavLabel, ProductsGate } from '../../shared/ui/LayoutParts';
import type { BankOutletContext } from './bankContext';

const Notifications = lazy(() => import('../../shared/ui/Notifications').then(module => ({ default: module.Notifications })));
const Backoffice = lazy(() => import('./Backoffice').then(module => ({ default: module.Backoffice })));
const BackofficeCard = lazy(() => import('./BackofficeCard').then(module => ({ default: module.BackofficeCard })));
const BackofficeFeed = lazy(() => import('./BackofficeFeed').then(module => ({ default: module.BackofficeFeed })));
const BackofficeLoan = lazy(() => import('./BackofficeLoan').then(module => ({ default: module.BackofficeLoan })));
const BackofficeLoans = lazy(() => import('./BackofficeLoans').then(module => ({ default: module.BackofficeLoans })));
const BackofficeMetrics = lazy(() => import('./BackofficeMetrics').then(module => ({ default: module.BackofficeMetrics })));
const BackofficeOffers = lazy(() => import('./BackofficeOffers').then(module => ({ default: module.BackofficeOffers })));
const BackofficeAgents = lazy(() => import('./BackofficeAgents').then(module => ({ default: module.BackofficeAgents })));

function BankLayout() {
  const { refresh } = useStore();

  const bank = useBankUser();
  const signedIn = bank.name !== null;
  const path = useLocation().pathname.replace(/\/$/, '');
  const offersScreen = path === '/backoffice/offers';
  const staffScreen = path === '/backoffice/metrics' || path === '/backoffice/feed' || path === '/backoffice/agents';
  // Кому доступен экран: предложения — менеджер, маркетинг и аналитик, метрики и лента — аналитик и маркетинг, остальное — аналитик
  const allowed = offersScreen ? bank.isManager || bank.isMarketing || bank.isUnderwriter : staffScreen ? bank.isUnderwriter || bank.isMarketing : bank.isUnderwriter;
  const screen = offersScreen
    ? { what: 'Предложения клиентам', who: 'Менеджер, маркетинг или кредитный аналитик' }
    : staffScreen
      ? { what: path.endsWith('feed') ? 'Лента клиентов' : path.endsWith('agents') ? 'Агенты банка' : 'Метрики пилота', who: 'Аналитик или маркетинг' }
      : { what: path === '/backoffice' ? 'Очередь заявок' : path.startsWith('/backoffice/loans') ? 'Кредитный портфель' : 'Карточка заявки', who: 'Кредитный аналитик' };
  const position = bank.isUnderwriter ? 'Кредитный аналитик МСБ' : bank.isManager ? 'Менеджер продаж МСБ' : 'Маркетинг МСБ';
  const context: BankOutletContext = { bank };
  const demo = import.meta.env.VITE_DEMO === 'true';
  // Демо: сменить роль, не вспоминая логин. На проде роль выдаёт руководитель
  const signInAs = (login: string) => {
    rememberDemoLogin(login);
    bank.logout();
  };
  return (
    <>
      {import.meta.env.VITE_DEMO === 'true' && <DemoBar bank canControl={bank.isUnderwriter && import.meta.env.VITE_DEMO_CONTROLS === 'true'} />}
      <div className="shell bank">
        <aside className="sidebar dark">
          {/* Логотип ведёт на рабочий экран роли: очередь заявок открыта только аналитику */}
          <Logo to={!signedIn || bank.isUnderwriter ? '/backoffice/' : bank.isManager ? '/backoffice/offers' : '/backoffice/metrics'} inverted subtitle="бэк-офис банка" />
          <nav>
            {(!signedIn || bank.isUnderwriter) && (
              <NavLink to="/backoffice" end>
                <BriefcaseMIcon aria-hidden={true} />
                <NavLabel full="Очередь заявок" short="Очередь" />
              </NavLink>
            )}
            {signedIn && bank.isUnderwriter && (
              <NavLink to="/backoffice/notifications">
                <BellMIcon aria-hidden={true} />
                <NavLabel full="Уведомления" short="Уведомления" />
              </NavLink>
            )}
            {signedIn && bank.isUnderwriter && (
              <NavLink to="/backoffice/loans">
                <BanknotesMIcon aria-hidden={true} />
                <NavLabel full="Портфель" short="Портфель" />
              </NavLink>
            )}
            {signedIn && (bank.isManager || bank.isMarketing || bank.isUnderwriter) && (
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
                <NavLink to="/backoffice/agents">
                  <UsersMIcon aria-hidden={true} />
                  <NavLabel full="Агенты" short="Агенты" />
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
              {demo && (
                <button className="link-btn" style={{ color: 'rgba(255,255,255,.6)' }} onClick={() => signInAs(bank.isUnderwriter ? 'manager' : 'analyst')}>
                  Сменить роль: {bank.isUnderwriter ? 'менеджер' : 'аналитик'}
                </button>
              )}
              <button className="link-btn" style={{ color: 'rgba(255,255,255,.6)' }} onClick={bank.logout}>
                <ShieldIcon size={16} /> Выйти из бэк-офиса
              </button>
            </div>
          )}
        </aside>
        <div className="content">
          {!bank.checked ? <p role="status">Проверяем вход в банк…</p> : bank.loadError ? <section className="card">
            <p role="alert">{bank.loadError}</p><button onClick={bank.retry}>Повторить</button> <button onClick={bank.logout}>Выйти</button>
          </section> : signedIn ? (
            path === '/backoffice' && !bank.isUnderwriter ? (
              <Navigate replace to={bank.isManager ? '/backoffice/offers' : '/backoffice/metrics'} />
            ) : !allowed ? (
              <NoAccess what={screen.what} who={screen.who} you={position}>
                {bank.isUnderwriter && <Link to="/backoffice" className="link">Очередь заявок</Link>}
                <Link to="/backoffice/offers" className="link">Возможности</Link>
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


export function BankApp() {
  return (
    <Routes>
      <Route path="/backoffice" element={<BankLayout />}>
        <Route index element={<Backoffice />} />
        <Route path="metrics" element={<BackofficeMetrics />} />
        <Route path="notifications" element={<main className="page"><Notifications base="/backoffice" /></main>} />
        <Route path="feed" element={<BackofficeFeed />} />
        <Route path="agents" element={<BackofficeAgents />} />
        <Route path="offers" element={<BackofficeOffers />} />
        <Route path="loans" element={<BackofficeLoans />} />
        <Route path="loans/:id" element={<BackofficeLoan />} />
        <Route path=":id" element={<BackofficeCard />} />
      </Route>
      <Route path="*" element={<Navigate to="/backoffice/" replace />} />
    </Routes>
  );
}
