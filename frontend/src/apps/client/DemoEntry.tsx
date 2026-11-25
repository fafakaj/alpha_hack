import { useEffect } from 'react';
import { Navigate, useNavigate, useParams } from 'react-router-dom';
import { PERSONAS } from '../../shared/domain/personas';
import { useStore } from '../../shared/state/store';

export function DemoEntry() {
  const { id } = useParams();
  const persona = PERSONAS.find(p => p.id === id);
  const { login } = useStore();
  const navigate = useNavigate();
  useEffect(() => {
    if (import.meta.env.VITE_DEMO !== 'true' || !persona) return;
    login({ personaId: persona.id, userName: persona.user.name, role: persona.user.role });
    navigate('/app/', { replace: true });
  }, [persona, login, navigate]);
  return persona && import.meta.env.VITE_DEMO === 'true' ? null : <Navigate to="/app/start" replace />;
}
