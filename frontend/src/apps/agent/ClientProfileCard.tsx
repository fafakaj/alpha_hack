import { useEffect, useState } from 'react';
import { call, type ClientProfile } from './api';
import { InlineLoader } from '../../shared/ui/Loading';

export function ClientProfileCard({ inn }: { inn: string }) {
  const [profile, setProfile] = useState<ClientProfile>();
  const [error, setError] = useState('');
  const [attempt, setAttempt] = useState(0);
  useEffect(() => {
    let active = true;
    setProfile(undefined);
    setError('');
    call<ClientProfile>(`/clients/${encodeURIComponent(inn)}`)
      .then((result) => {
        if (active) setProfile(result);
      })
      .catch((e) => {
        if (active) setError(e.message);
      });
    return () => {
      active = false;
    };
  }, [inn, attempt]);
  if (error)
    return (
      <p role="alert">
        {error} <button onClick={() => setAttempt((n) => n + 1)}>Повторить</button>
      </p>
    );
  if (!profile)
    return (
      <section className="card">
        <InlineLoader title="Загружаем реквизиты…" />
      </section>
    );
  return (
    <section className="card">
      <h2>{profile.name}</h2>
      <p>
        {profile.form} · Регион: {profile.region}
      </p>
      <p>
        ИНН {profile.inn} · ОГРН {profile.ogrn} · ОКВЭД {profile.okved}
      </p>
    </section>
  );
}
