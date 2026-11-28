import { GatedButton } from '../access/Gated';
import { Input } from '@alfalab/core-components/input';
import { useState, type FormEvent } from 'react';

/** Вход сотрудника банка. Права на экраны определяет сервер после входа. */
export function BankLogin({ onLogin }: { onLogin: (login: string, password: string) => Promise<void> }) {
  const [login, setLogin] = useState(import.meta.env.VITE_DEMO === 'true' ? 'analyst' : '');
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
        <p className="muted">Аналитик рассматривает заявки, менеджер работает с предложениями, маркетолог ведёт кампании. После входа вы увидите разделы своей роли.</p>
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
        {import.meta.env.VITE_DEMO === 'true' && <p className="small muted">
          Демо-стенд: логин <b>analyst</b>, пароль <b>alfa-demo</b> (задаются в .env). В банке здесь будет единый вход сотрудника (OIDC).
        </p>}
      </form>
    </main>
  );
}
