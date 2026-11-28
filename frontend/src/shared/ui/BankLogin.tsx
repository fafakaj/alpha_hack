import { GatedButton } from '../access/Gated';
import { Input } from '@alfalab/core-components/input';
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

  return (
    <main className="page bank-login">
      <form className="card" onSubmit={submit}>
        <h1>Вход для сотрудников банка</h1>
        <p className="muted">Аналитик рассматривает заявки и показывает клиентам предложения, менеджер работает с предложениями, маркетолог ведёт кампании. После входа вы увидите разделы своей роли.</p>
        {DEMO && (
          <fieldset className="loan-behaviour">
            <legend className="label">Роль на демо-стенде</legend>
            {DEMO_ROLES.map(([value, name, what]) => (
              <label key={value} className={login === value ? 'on' : ''}>
                <input type="radio" name="bank-role" checked={login === value} onChange={() => setLogin(value)} />
                <span>
                  <b>{name}</b> <small className="muted">· {what}</small>
                </span>
              </label>
            ))}
          </fieldset>
        )}
        <Input block size={56} label="Логин" value={login} onChange={(_, { value }) => setLogin(value)} autoComplete="username" />
        <Input
          block size={56} label="Пароль" type={showPassword ? 'text' : 'password'}
          value={password} onChange={(_, { value }) => setPassword(value)}
          autoComplete="current-password" error={error ?? undefined}
          rightAddons={<button type="button" className="link-btn" onClick={() => setShowPassword(!showPassword)}>
            {showPassword ? 'Скрыть пароль' : 'Показать пароль'}
          </button>}
        />
        <GatedButton view="accent" size={56} block type="submit" loading={busy} reason={!login.trim() ? 'Введите логин' : !password ? 'Введите пароль' : null}>
          Войти
        </GatedButton>
        {DEMO && <p className="small muted">
          Демо-стенд: логины <b>analyst</b>, <b>manager</b>, <b>marketing</b>, пароль <b>alfa-demo</b> (задаются в .env). Предложения клиентам показывают аналитик и менеджер. В банке здесь будет единый вход сотрудника (OIDC).
        </p>}
      </form>
    </main>
  );
}
