import { useMemo } from 'react';
import { NavLink, Navigate, Route, Routes, useLocation, useNavigate } from 'react-router-dom';
import { buildForecast } from './domain/cashflow';
import { PERSONAS, personaById } from './domain/personas';
import { useStore } from './state/store';
import { Home } from './pages/Home';
import { Products } from './pages/Products';
import { Simulator } from './pages/Simulator';
import { Apply } from './pages/Apply';
import { ApplicationPage } from './pages/ApplicationPage';
import { Applications } from './pages/Applications';
import { Backoffice } from './pages/Backoffice';
import { BackofficeCard } from './pages/BackofficeCard';

export function usePersona() {
  const { personaId } = useStore();
  return useMemo(() => {
    const persona = personaById(personaId);
    const forecast = buildForecast(persona);
    const reg = new Date(persona.company.registeredAt);
    const now = new Date();
    const businessAgeMonths = (now.getFullYear() - reg.getFullYear()) * 12 + now.getMonth() - reg.getMonth() - (now.getDate() < reg.getDate() ? 1 : 0);
    return { persona, forecast, businessAgeMonths };
  }, [personaId]);
}

/** Роль определяется разделом: вход в прототипе отключён, переключение — в демо-панели */
function useIsBank() {
  return useLocation().pathname.startsWith('/backoffice');
}

function DemoBar() {
  const store = useStore();
  const navigate = useNavigate();
  const bank = useIsBank();
  return (
    <div className="demo-bar">
      <b>Режим демо</b>
      <label>
        Клиент:{' '}
        <select value={store.personaId} onChange={(e) => store.setPersona(e.target.value)}>
          {PERSONAS.map((p) => (
            <option key={p.id} value={p.id}>
              {p.emoji} {p.shortName}
            </option>
          ))}
        </select>
      </label>
      <span className="seg" role="group" aria-label="Роль">
        <button className={bank ? '' : 'on'} onClick={() => navigate('/')}>
          Кабинет клиента
        </button>
        <button className={bank ? 'on' : ''} onClick={() => navigate('/backoffice')}>
          Бэк-офис банка
        </button>
      </span>
      <label title="Имитация сбоя внешнего источника: заявка не падает, а ждёт и повторяет запрос">
        <input type="checkbox" checked={store.bkiDown} onChange={(e) => store.setBkiDown(e.target.checked)} /> БКИ недоступно
      </label>
      {store.bkiDown && <span className="warn">● конвейер повторяет запросы к бюро</span>}
      <span className="spacer" />
      <span style={{ opacity: 0.6 }} title="Вход, роли и подтверждение кодом описаны в docs/architecture.md §3 и в прототипе отключены для удобства демо">Вход отключён (прототип)</span>
      <button onClick={() => store.reset()}>Сбросить данные</button>
    </div>
  );
}

function Header() {
  const bank = useIsBank();
  const { persona } = usePersona();
  const links =
    !bank
      ? [
          { to: '/', label: 'Главная', end: true },
          { to: '/products', label: 'Подобрать кредит' },
          { to: '/simulator', label: 'Симулятор' },
          { to: '/applications', label: 'Мои заявки' },
        ]
      : [{ to: '/backoffice', label: 'Очередь заявок', end: false }];
  return (
    <header className="header">
      <div className="header-inner">
        <NavLink to={bank ? '/backoffice' : '/'} className="logo">
          <span className="logo-mark">А</span>
          <span>
            Альфа Вовремя
            <small>прототип для Альфа Хак 2026</small>
          </span>
        </NavLink>
        <nav className="nav">
          {links.map((l) => (
            <NavLink key={l.to} to={l.to} end={l.end}>
              {l.label}
            </NavLink>
          ))}
        </nav>
        <div className="user">
          {!bank ? (
            <>
              <b>{persona.user.name}</b>
              {persona.company.name}
            </>
          ) : (
            <>
              <b>Елена Волкова</b>
              Кредитный аналитик МСБ
            </>
          )}
        </div>
      </div>
    </header>
  );
}

export function App() {
  return (
    <>
      <DemoBar />
      <Header />
      <Routes>
        <Route path="/" element={<Home />} />
        <Route path="/products" element={<Products />} />
        <Route path="/simulator" element={<Simulator />} />
        <Route path="/apply/:productId" element={<Apply />} />
        <Route path="/applications" element={<Applications />} />
        <Route path="/applications/:id" element={<ApplicationPage />} />
        <Route path="/backoffice" element={<Backoffice />} />
        <Route path="/backoffice/:id" element={<BackofficeCard />} />
        <Route path="*" element={<Navigate to="/" replace />} />
      </Routes>
    </>
  );
}
