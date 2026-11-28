import { useEffect, useRef } from 'react';
import { Navigate, useParams } from 'react-router-dom';
import { PERSONAS } from '../../shared/domain/personas';
import { useStore } from '../../shared/state/store';

export function DemoEntry() {
  const { id } = useParams();
  const persona = PERSONAS.find(p => p.id === id);
  const { login, session } = useStore();
  const demoEnabled = import.meta.env.VITE_DEMO === 'true';
  const signedIn = !!persona && session?.personaId === persona.id;
  const started = useRef<string | null>(null);
  useEffect(() => {
    if (!demoEnabled || !persona || signedIn || started.current === persona.id) return;
    started.current = persona.id;
    login({ personaId: persona.id, userName: persona.user.name, role: persona.user.role });
  }, [demoEnabled, persona, signedIn, login]);

  if (!demoEnabled || !persona) return <Navigate to="/app/start" replace />;
  if (signedIn) return <Navigate to="/app/" replace />;
  return <p role="status">Открываем кабинет…</p>;
}
