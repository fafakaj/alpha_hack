import { useEffect, useMemo, useState } from 'react';
import { api, type CashflowDto } from '../api/client';
import { buildForecast, type CashflowForecast, type DayPoint } from '../domain/cashflow';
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

/**
 * Прогноз денежного потока и предложение радара — из API (тот же расчёт, что у конвейера банка).
 * Пока ответа нет или сервер недоступен — локальный прогноз как черновик.
 */
export function useBankCashflow() {
  const { persona, forecast: local } = usePersona();
  const [state, setState] = useState<{
    inn: string;
    forecast: CashflowForecast;
    radar: { amount: number } | null;
    activeOverdraft: { amount: number; number: string } | null;
  } | null>(null);
  useEffect(() => {
    let alive = true;
    api
      .cashflow(persona.company.inn)
      .then(
        (dto) =>
          alive &&
          setState({
            inn: persona.company.inn,
            forecast: fromDto(dto),
            radar: dto.radarOffer ? { amount: dto.radarOffer.amount } : null,
            activeOverdraft: dto.activeOverdraft ? { amount: dto.activeOverdraft.amount, number: dto.activeOverdraft.number } : null,
          }),
      )
      .catch(() => alive && setState(null));
    return () => {
      alive = false;
    };
  }, [persona.company.inn]);
  const fresh = state?.inn === persona.company.inn;
  return { forecast: fresh ? state.forecast : local, radar: fresh ? state.radar : undefined, activeOverdraft: fresh ? state.activeOverdraft : null, fromBank: fresh };
}

function fromDto(dto: CashflowDto): CashflowForecast {
  const toPoint = (p: CashflowDto['points'][number]): DayPoint => ({
    date: new Date(`${p.date}T00:00:00`),
    balance: p.balance,
    income: 0,
    outflows: p.payments.map((name) => ({ name, amount: 0, dayOfMonth: 0 })),
    forecast: p.isForecast,
  });
  return {
    history: dto.points.filter((p) => !p.isForecast).map(toPoint),
    forecast: dto.points.filter((p) => p.isForecast).map(toPoint),
    gap: dto.gap
      ? {
          date: new Date(`${dto.gap.date}T00:00:00`),
          daysAhead: dto.gap.daysAhead,
          amount: dto.gap.amount,
          causes: dto.gap.causes.map((c) => ({ name: c.name, amount: c.amount, dayOfMonth: 0 })),
          suggestedLimit: dto.gap.suggestedLimit,
          structural: dto.gap.structural,
          recoveryDate: dto.gap.recoveryDate ? new Date(`${dto.gap.recoveryDate}T00:00:00`) : null,
        }
      : null,
    monthlyTurnover: [],
  };
}
