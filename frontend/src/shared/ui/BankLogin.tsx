import { GatedNativeButton } from '../access/Gated';
import { ArrowIcon } from './Icons';
import { useState, type FormEvent } from 'react';

const DEMO = import.meta.env.VITE_DEMO === 'true';
/** Демо-учётки ролей (логины по умолчанию из .env.example) */
const DEMO_ROLES: Array<[string, string, string]> = [
  ['analyst', 'Аналитик', 'заявки, кредиты и предложения'],
  ['manager', 'Менеджер', 'предложения клиентам'],
  ['marketing', 'Маркетинг', 'кампании и метрики'],
];
const HINT_KEY = 'alfa-bank-login-hint';

/** Запомнить роль для следующего входа на демо-стенде: «Сменить роль» в боковой панели */
export function rememberDemoLogin(login: string) {
  sessionStorage.setItem(HINT_KEY, login);
}

/** Вход сотрудника банка. Права на экраны определяет сервер после входа. */
export function BankLogin({ onLogin }: { onLogin: (login: string, password: string) => Promise<void> }) {
  const [login, setLogin] = useState(() => (DEMO ? sessionStorage.getItem(HINT_KEY) ?? 'analyst' : ''));
  const [password, setPassword] = useState('');
  const [showPassword, setShowPassword] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (busy || !login.trim() || !password) return;
    setBusy(true);
    setError(null);
    try {
      await onLogin(login.trim(), password);
    } catch (err) {
      setError((err as Error).message);
    } finally {
      setBusy(false);
    }
  };

  // Форма — как вход в кабинет клиента (карточка онбординга), цвета — чёрные, как у бэк-офиса
  return (
    <main className="page bank-login">
      <form className="ob-card bank-login-card" onSubmit={submit} aria-busy={busy || undefined}>
        <h1>Вход для сотрудников банка</h1>
        <p className="muted">Аналитик рассматривает заявки и показывает клиентам предложения, менеджер работает с предложениями, маркетолог ведёт кампании. После входа вы увидите разделы своей роли.</p>
        {DEMO && (
          <fieldset className="bank-roles">
            <legend className="inn-label">Роль на демо-стенде</legend>
            {DEMO_ROLES.map(([value, name, what]) => (
              <label key={value} className={login === value ? 'on' : ''}>
                <input type="radio" name="bank-role" checked={login === value} onChange={() => setLogin(value)} />
                <b>{name}</b>
                <small>{what}</small>
              </label>
            ))}
          </fieldset>
        )}
        <label className="ob-field">
          <span>Логин</span>
          <input value={login} onChange={(e) => setLogin(e.target.value)} autoComplete="username" disabled={busy} />
        </label>
        <div className="ob-field">
          <label htmlFor="bank-password">Пароль</label>
          <span className="bank-password">
            <input
              id="bank-password" type={showPassword ? 'text' : 'password'} value={password} onChange={(e) => setPassword(e.target.value)}
              autoComplete="current-password" disabled={busy}
              aria-invalid={error ? true : undefined} aria-describedby={error ? 'bank-login-error' : undefined}
            />
            <button type="button" className="link-btn" onClick={() => setShowPassword(!showPassword)}>
              {showPassword ? 'Скрыть пароль' : 'Показать пароль'}
            </button>
          </span>
        </div>
        {error && <p className="ob-error" id="bank-login-error" role="alert">{error}</p>}
        <div className="ob-actions">
          {DEMO ? <p className="small muted">
            Демо-стенд: логины <b>analyst</b>, <b>manager</b>, <b>marketing</b>, пароль <b>alfa-demo</b> (задаются в .env). В банке здесь будет единый вход сотрудника (OIDC).
          </p> : <span />}
          <GatedNativeButton className="btn dark" disabled={busy} reason={!login.trim() ? 'Введите логин' : !password ? 'Введите пароль' : null}>
            Войти <ArrowIcon size={18} />
          </GatedNativeButton>
        </div>
      </form>
    </main>
  );
}
