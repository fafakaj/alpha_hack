import { Switch } from '@alfalab/core-components/switch';
import { Suspense, lazy, useState } from 'react';
import { Link, NavLink, Navigate, Outlet, Route, Routes, useLocation, useNavigate } from 'react-router-dom';
import { BanknotesMIcon } from '@alfalab/icons-glyph/BanknotesMIcon';
import { BriefcaseMIcon } from '@alfalab/icons-glyph/BriefcaseMIcon';
import { ChartLineAscMIcon } from '@alfalab/icons-glyph/ChartLineAscMIcon';
import { DocumentsLinesMIcon } from '@alfalab/icons-glyph/DocumentsLinesMIcon';
import { NoAccess } from '../../shared/access/Gated';
import { Logo } from '../../shared/ui/Brand';
import { ErrorToast, GiftIcon, NavLabel, ProductsGate } from '../../shared/ui/Chrome';
import { ConfirmDialog } from '../../shared/ui/ConfirmDialog';
import { DemoBar, publicUrl } from '../../shared/ui/DemoBar';
import { MascotLoader } from '../../shared/ui/MascotLoader';
import { ShieldIcon } from '../../shared/ui/Icons';
import { Notifications } from '../../shared/ui/Inbox';
import { api } from './api';
import { BankLogin } from './BankLogin';
import { Backoffice } from './pages/Backoffice';
import type { BankOutletContext } from './pages/bankContext';
import { useBankUser, useStore } from './state/store';

// Экраны грузятся по переходу: первый экран не ждёт остальные (J4-R3)
const BackofficeCard = lazy(() => import('./pages/BackofficeCard').then((m) => ({ default: m.BackofficeCard })));
const BackofficeFeed = lazy(() => import('./pages/BackofficeFeed').then((m) => ({ default: m.BackofficeFeed })));
const BackofficeLoan = lazy(() => import('./pages/BackofficeLoan').then((m) => ({ default: m.BackofficeLoan })));
const BackofficeLoans = lazy(() => import('./pages/BackofficeLoans').then((m) => ({ default: m.BackofficeLoans })));
const BackofficeMetrics = lazy(() => import('./pages/BackofficeMetrics').then((m) => ({ default: m.BackofficeMetrics })));
const BackofficeOffers = lazy(() => import('./pages/BackofficeOffers').then((m) => ({ default: m.BackofficeOffers })));

/** Демо банка: сбой источника, сброс данных и переход на публичный вход. Сервер пускает только сотрудника (J11-R6) */
function BankDemo({ signedIn }: { signedIn: boolean }) {
  const store = useStore();
  const [confirmReset, setConfirmReset] = useState(false);
  return (
    <DemoBar online={store.online}>
      <a href={`${publicUrl()}/app`}>Кабинет клиента</a>
      <a href={`${publicUrl()}/agent/`}>Кабинет агента</a>
      {signedIn && (
        <>
          <span title="Имитация сбоя внешнего источника: заявка не падает, а ждёт и повторяет запрос">
            <Switch size={20} colors="inverted" checked={store.bkiDown} onChange={(_, { checked }) => void store.setBkiDown(checked).catch(() => undefined)} label="БКИ недоступно" />
          </span>
          {store.bkiDown && <span className="warn">● конвейер повторяет запросы к бюро</span>}
          <button className="demo-reset" onClick={() => setConfirmReset(true)} aria-haspopup="dialog">
            Сбросить данные
          </button>
          <ConfirmDialog open={confirmReset} title="Сбросить демо-данные?" confirmLabel="Сбросить" onConfirm={() => void store.reset().catch(() => undefined)} onClose={() => setConfirmReset(false)}>
            <p>Все заявки, решения и действия в ленте удалятся, стенд вернётся к начальным данным. Отменить сброс нельзя.</p>
          </ConfirmDialog>
        </>
      )}
    </DemoBar>
  );
}

function BankLayout() {
  const store = useStore();
  const navigate = useNavigate();
  const bank = useBankUser();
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
      <BankDemo signedIn={signedIn} />
      <div className="shell bank">
        <aside className="sidebar dark">
          <Logo to="/backoffice/" inverted subtitle="бэк-офис банка" />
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
                <Suspense fallback={<MascotLoader title="Открываем экран" />}><Outlet context={context} /></Suspense>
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
                await store.refresh();
              }}
            />
          )}
        </div>
      </div>
      <ErrorToast error={store.error} clearError={store.clearError} />
    </>
  );
}

export function App() {
  return (
    <Routes>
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
      <Route path="*" element={<Navigate to="/backoffice" replace />} />
    </Routes>
  );
}
