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
import '../../styles.css';
import '../../loans.css';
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
}
function Login({ onLogin }: { onLogin(): void }) {
  const [busy, setBusy] = useState(false);
  const [showPassword, setShowPassword] = useState(false);
  const [error, setError] = useState('');
  return (
    <main className="agent-shell agent-login">
      <a href="/">Альфа Вовремя</a>
      <form
        className="card"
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
        {import.meta.env.VITE_DEMO === 'true' && <p className="muted">Демо: sokolova или demin, пароль alfa-demo.</p>}
        {error && <p role="alert">{error}</p>}
        <button disabled={busy}>{busy ? 'Входим…' : 'Войти'}</button>
      </form>
    </main>
  );
}
function Cabinet() {
  const { pathname } = useLocation();
  const [token, setToken] = useState(getToken);
  const [version, setVersion] = useState(0);
  const [data, setData] = useState<Portfolio>();
  const [error, setError] = useState('');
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
        const [me, applications, clients, tasks, commissions, notifications, offers] = await Promise.all([
          call<Me>('/me'),
          call<Application[]>('/applications'),
          call<Mandate[]>('/clients'),
          call<Task[]>('/tasks'),
          call<Commission[]>('/commissions'),
          call<Notes>('/notifications'),
          call<AssignedOffer[]>('/offers'),
        ]);
        if (alive) {
          setData({ me, applications, clients, tasks, commissions, notifications, offers });
          setError('');
        }
      } catch (err) {
        if (alive) {
          setError((err as Error).message);
        }
      }
    }
    void load();
    const timer = window.setInterval(() => {
      if (document.visibilityState === 'visible') refresh();
    }, 30000);
    return () => {
      alive = false;
      window.clearInterval(timer);
    };
  }, [token, pathname, version, refresh]);
  if (!token) return <Login onLogin={() => setToken(getToken())} />;
  return (
    <div className="agent-shell">
      <a className="skip-link" href="#agent-content">
        К содержимому
      </a>
      <header className="agent-head">
        <div>
          <a href="/">Альфа Вовремя</a>
          <strong>Кабинет агента</strong>
        </div>
        <span>
          {data?.me.name}
          <small>{data?.me.organization}</small>
        </span>
        <button className="subtle" onClick={signOut}>
          Выйти
        </button>
      </header>
      <nav className="agent-nav" aria-label="Кабинет агента">
        <NavLink end to="/agent/">
          Задачи и заявки
        </NavLink>
        <NavLink to="/agent/clients">Клиенты</NavLink>
        <NavLink to="/agent/commissions">Вознаграждение</NavLink>
        <NavLink to="/agent/notifications">Уведомления {data?.notifications.unread || ''}</NavLink>
      </nav>
      <main id="agent-content">
        {error && (
          <div role="alert">
            {error} <button onClick={refresh}>Повторить</button>
          </div>
        )}
        {!data && error ? null : !data ? (
          <p role="status">Загружаем кабинет…</p>
        ) : (
          <Routes>
            <Route path="/agent" element={<Home data={data} />} />
            <Route path="/agent/clients" element={<Clients data={data} refresh={refresh} />} />
            <Route path="/agent/clients/:inn" element={<Clients data={data} refresh={refresh} />} />
            <Route path="/agent/clients/:inn/new" element={<DraftEditor data={data} refresh={refresh} />} />
            <Route
              path="/agent/clients/:inn/applications/:id"
              element={<ApplicationScreen applications={data.applications} clients={data.clients} refresh={refresh} />}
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
        )}
      </main>
    </div>
  );
}
createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <BrowserRouter>
      <Suspense fallback={<p role="status">Загрузка…</p>}><Cabinet /></Suspense>
    </BrowserRouter>
  </StrictMode>,
);
