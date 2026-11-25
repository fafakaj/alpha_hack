import { GatedButton } from '../../shared/access/Gated';
import { Input } from '@alfalab/core-components/input';
import { PasswordInput } from '@alfalab/core-components/password-input';
import { useState, type FormEvent } from 'react';

/** Вход аналитика: без него бэк-офис (очередь, снимки БКИ, решения) недоступен. Демо-учётка подписана под формой */
export function BankLogin({ onLogin }: { onLogin: (login: string, password: string) => Promise<void> }) {
  const [login, setLogin] = useState('analyst');
  const [password, setPassword] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const submit = async (e: FormEvent) => {
    e.preventDefault();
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
        <p className="muted">Очередь заявок, данные бюро и решения доступны только кредитным аналитикам.</p>
        <Input block size={56} label="Логин" value={login} onChange={(_, { value }) => setLogin(value)} autoComplete="username" />
        <PasswordInput block size={56} label="Пароль" value={password} onChange={(_, { value }) => setPassword(value)} autoComplete="current-password" error={error ?? undefined} />
        <GatedButton view="accent" size={56} block type="submit" loading={busy} reason={!login ? 'Введите логин' : !password ? 'Введите пароль' : null}>
          Войти
        </GatedButton>
        <p className="small muted">
          Демо-стенд: логин <b>analyst</b>, пароль <b>alfa-demo</b> (задаются в .env). В банке здесь будет единый вход сотрудника (OIDC).
        </p>
      </form>
    </main>
  );
}
