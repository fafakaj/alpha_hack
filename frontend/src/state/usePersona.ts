import { useMemo } from 'react';
import { buildForecast } from '../domain/cashflow';
import { personaById } from '../domain/personas';
import { useStore } from './store';

/** Данные текущей компании: профиль, прогноз денежного потока, возраст бизнеса */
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
