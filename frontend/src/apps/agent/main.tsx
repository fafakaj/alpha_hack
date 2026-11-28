import { lazy, StrictMode, Suspense, useCallback, useEffect, useState } from 'react';
import { createRoot } from 'react-dom/client';
import { BrowserRouter, Link, NavLink, Navigate, Route, Routes, useLocation } from 'react-router-dom';
import {
  call,
  getToken,
  saveToken,
  type Application,
  type AssignedOffer,
  type Commission,
  type Mandate,
  type Me,
  type Notes,
  type Task,
} from './api';
import { BellMIcon } from '@alfalab/icons-glyph/BellMIcon';
import { BriefcaseMIcon } from '@alfalab/icons-glyph/BriefcaseMIcon';
import { UsersMIcon } from '@alfalab/icons-glyph/UsersMIcon';
import { WalletLineMIcon } from '@alfalab/icons-glyph/WalletLineMIcon';
import { Logo } from '../../shared/ui/Brand';
import { LogoutIcon } from '../../shared/ui/Icons';
import { AgentChat } from './AgentChat';
import type { AgentAgreement } from '../../shared/ui/AgentDeal';
import { NavLabel } from '../../shared/ui/LayoutParts';
import { Mascot, MascotFace } from '../../shared/ui/Mascot';
import { MascotLoader } from '../../shared/ui/MascotLoader';
import '../../styles.css';
import '../../cabinet.css';
import '../../loans.css';
import '../../motion.css';
import './agent.css';

const Home = lazy(() => import('./Cabinet').then(module => ({ default: module.Home })));
const Clients = lazy(() => import('./Cabinet').then(module => ({ default: module.Clients })));
const Commissions = lazy(() => import('./Cabinet').then(module => ({ default: module.Commissions })));
const Notifications = lazy(() => import('./Cabinet').then(module => ({ default: module.Notifications })));
const DraftEditor = lazy(() => import('./ApplicationScreen').then(module => ({ default: module.DraftEditor })));
const ApplicationScreen = lazy(() => import('./ApplicationScreen').then(module => ({ default: module.ApplicationScreen })));

export interface Portfolio {
  me: Me;
  offers: AssignedOffer[];
  applications: Application[];
  clients: Mandate[];
  tasks: Task[];
  commissions: Commission[];
  notifications: Notes;
  /** Агентский договор с банком; нет — кабинет работает, раздел «Вознаграждение» просит обратиться к куратору. */
  agreement?: AgentAgreement;
}
function Login({ onLogin }: { onLogin(): void }) {
  const [busy, setBusy] = useState(false);
  const [showPassword, setShowPassword] = useState(false);
  const [error, setError] = useState('');
  return (
    <main className="agent-login">
      <section className="agent-login-hero">
        <span className="agent-login-grid" aria-hidden="true" />
        <Logo to="/" subtitle="для агентов и брокеров" />
        <div className="agent-login-copy">
          <p className="agent-eyebrow">Партнёрская программа МСБ</p>
          <p className="agent-login-title">Кабинет кредитного агента</p>
          <p>Готовьте заявки клиентов, следите, чей ход, и получайте вознаграждение после выдачи.</p>
          <ul className="agent-login-points">
            <li>Доступ к клиенту — только с его согласия</li>
            <li>Заявка уходит в банк после подтверждения клиентом</li>
            <li>Вознаграждение видно сразу после выдачи</li>
          </ul>
        </div>
        <div className="agent-login-mascot">
          <span className="agent-login-glow" aria-hidden="true" />
          <Mascot pose="open" height={240} className="agent-login-cat" />
        </div>
      </section>
      <div className="agent-shell agent-login-side">
        <form
          className="card agent-holo"
          onSubmit={async (e) => {
            e.preventDefault();
            if (busy) return;
            const fields = new FormData(e.currentTarget);
            setBusy(true);
            setError('');
            try {
              const data = await call<{ accessToken: string }>('/login', 'POST', {
                login: String(fields.get('login') ?? '').trim(),
                password: fields.get('password'),
              });
              saveToken(data.accessToken);
              onLogin();
            } catch (err) {
              setError((err as Error).message);
            } finally {
              setBusy(false);
            }
          }}
        >
          <h1>Вход для агента</h1>
          <label>
            Логин
            <input name="login" required autoComplete="username" autoFocus />
          </label>
          <label>
            Пароль
            <input name="password" type={showPassword ? 'text' : 'password'} required autoComplete="current-password" />
          </label>
          <button type="button" className="subtle" aria-pressed={showPassword} onClick={() => setShowPassword(!showPassword)}>{showPassword ? 'Скрыть пароль' : 'Показать пароль'}</button>
          {error && <p role="alert">{error}</p>}
          <button type="submit" className="primary wide" disabled={busy} aria-busy={busy}>
            {busy && <span className="btn-spin" aria-hidden="true" />}
            {busy ? 'Входим…' : 'Войти'}
          </button>
          {import.meta.env.VITE_DEMO === 'true' && <p className="agent-demo-hint">
            Демо-стенд: логин <b>sokolova</b> или <b>demin</b>, пароль <b>alfa-demo</b>.
          </p>}
        </form>
      </div>
    </main>
  );
}
function Cabinet() {
  const { pathname } = useLocation();
  const [token, setToken] = useState(getToken);
  const [version, setVersion] = useState(0);
  const [data, setData] = useState<Portfolio>();
  const [error, setError] = useState('');
  const [chatOpen, setChatOpen] = useState(false);
  const refresh = useCallback(() => setVersion((n) => n + 1), []);
  const signOut = useCallback(() => {
    saveToken(null);
    setToken(null);
    setData(undefined);
    setError('');
  }, []);
  useEffect(() => {
    window.addEventListener('agent-session-ended', signOut);
    return () => window.removeEventListener('agent-session-ended', signOut);
  }, [signOut]);
  useEffect(() => {
    if (!token) return;
    let alive = true;
    async function load() {
      try {
        const [me, applications, clients, tasks, commissions, notifications, offers, agreement] = await Promise.all([
          call<Me>('/me'),
          call<Application[]>('/applications'),
          call<Mandate[]>('/clients'),
          call<Task[]>('/tasks'),
          call<Commission[]>('/commissions'),
          call<Notes>('/notifications'),
          call<AssignedOffer[]>('/offers'),
          call<AgentAgreement>('/agreement').catch(() => undefined),
        ]);
        if (alive) {
          setData({ me, applications, clients, tasks, commissions, notifications, offers, agreement });
          setError('');
        }
      } catch (err) {
        if (alive) {
          setError((err as Error).message);
        }
      }
    }
    void load();
    const refreshWhenVisible = () => {
      if (document.visibilityState === 'visible') refresh();
    };
    document.addEventListener('visibilitychange', refreshWhenVisible);
    const timer = window.setInterval(refreshWhenVisible, 30000);
    return () => {
      alive = false;
      document.removeEventListener('visibilitychange', refreshWhenVisible);
      window.clearInterval(timer);
    };
  }, [token, pathname, version, refresh]);
  if (!token) return <Login onLogin={() => setToken(getToken())} />;
  const unread = data?.notifications.unread ?? 0;
  const initial = data?.me.name.replace(/^[^А-ЯA-Z]*/, '').slice(0, 1) || 'А';
  return (
    <div className="shell agent">
      <a className="skip-link" href="#agent-content">
        К содержимому
      </a>
      <aside className="sidebar">
        <Logo to="/agent/" subtitle="кабинет агента" />
        <nav aria-label="Кабинет агента">
          <NavLink end to="/agent/">
            <BriefcaseMIcon aria-hidden={true} />
            <NavLabel full="Задачи и заявки" short="Заявки" />
          </NavLink>
          <NavLink to="/agent/clients">
            <UsersMIcon aria-hidden={true} />
            <NavLabel full="Клиенты" short="Клиенты" />
          </NavLink>
          <NavLink to="/agent/commissions">
            <WalletLineMIcon aria-hidden={true} />
            <NavLabel full="Вознаграждение" short="Доход" />
          </NavLink>
          <NavLink to="/agent/notifications">
            <BellMIcon aria-hidden={true} />
            <NavLabel full="Уведомления" short="Уведомл." />
            {unread > 0 && <span className="agent-badge">{unread}</span>}
          </NavLink>
        </nav>
        <div className="sidebar-foot">
          {data && (
            <button type="button" className="agent-cat-tip" title="Открыть чат с Альфакотом" aria-controls="agent-chat" aria-expanded={chatOpen} onClick={() => setChatOpen(true)}>
              <MascotFace size={40} />
              <span>
                <b>Альфакот на связи</b>
                <small>
                  {data.tasks.length ? `Задач для вас: ${data.tasks.length}` : 'Задач нет — можно выдохнуть'}
                </small>
              </span>
              <span className="agent-cat-go" aria-hidden="true">→</span>
            </button>
          )}
          <div className="who">
            <span className="avatar agent-avatar">{initial}</span>
            <span>
              <b>{data?.me.name}</b>
              <small>{data?.me.organization}</small>
            </span>
          </div>
          <button type="button" className="link-btn" onClick={signOut}>
            <LogoutIcon size={18} /> Выйти
          </button>
        </div>
      </aside>
      <div className="content">
        <main id="agent-content" className="page agent-shell">
          {error && (
            <div role="alert">
              {error} <button onClick={refresh}>Повторить</button>
            </div>
          )}
          {!data && error ? null : !data ? (
            <MascotLoader title="Загружаем кабинет…" />
          ) : (
            <div key={pathname} className="route-in">
              <Routes>
              <Route path="/agent" element={<Home data={data} />} />
              <Route path="/agent/clients" element={<Clients data={data} refresh={refresh} />} />
              <Route path="/agent/clients/:inn" element={<Clients data={data} refresh={refresh} />} />
              <Route path="/agent/clients/:inn/new" element={<DraftEditor data={data} refresh={refresh} />} />
              <Route
                path="/agent/clients/:inn/applications/:id"
                element={<ApplicationScreen clients={data.clients} refresh={refresh} />}
              />
              <Route path="/agent/commissions" element={<Commissions data={data} />} />
              <Route path="/agent/notifications" element={<Notifications data={data} refresh={refresh} />} />
              <Route
                path="/agent/*"
                element={
                  <>
                    <h1>Страница не найдена</h1>
                    <Link to="/agent/">К заявкам</Link>
                  </>
                }
              />
              <Route path="*" element={<Navigate to="/agent/" replace />} />
            </Routes>
            </div>
          )}
        </main>
      </div>
      {data && <AgentChat data={data} open={chatOpen} setOpen={setChatOpen} refresh={refresh} />}
    </div>
  );
}
createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <BrowserRouter>
      <Suspense fallback={<MascotLoader title="Загрузка…" />}><Cabinet /></Suspense>
    </BrowserRouter>
  </StrictMode>,
);
