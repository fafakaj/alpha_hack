import { useEffect, useMemo, useState } from 'react';
import { api } from '../api';
import type { CashflowDto, CompanyProfileDto } from '../../../shared/api/dto';
import type { CashflowForecast, DayPoint } from '../../../shared/domain/cashflow';
import { personaById } from '../../../shared/domain/personas';
import { useStore } from './store';

/**
 * Демо-персона текущей сессии: кто вошёл, карточка компании, сюжет. Цифры бизнеса (обороты, прогноз, решения) —
 * не отсюда, а из API: useBankCashflow и useCompanyProfile.
 */
export function usePersona() {
  const { personaId } = useStore();
  return useMemo(() => {
    const persona = personaById(personaId);
    const reg = new Date(persona.company.registeredAt);
    const now = new Date();
    const businessAgeMonths = (now.getFullYear() - reg.getFullYear()) * 12 + now.getMonth() - reg.getMonth() - (now.getDate() < reg.getDate() ? 1 : 0);
    return { persona, businessAgeMonths };
  }, [personaId]);
}

/**
 * Прогноз денежного потока, остаток на сегодня и предложение радара — из API (тот же расчёт, что у конвейера банка).
 * Пока ответа нет — forecast = null: экран показывает загрузку, а не локальную копию расчёта.
 */
export function useBankCashflow() {
  const { persona } = usePersona();
  const [state, setState] = useState<{
    inn: string;
    forecast: CashflowForecast;
    balanceToday: number;
    radar: { amount: number } | null;
    activeOverdraft: { amount: number; number: string } | null;
    coverage: CashflowDto['coverage'] | null;
  } | null>(null);
  const [error, setError] = useState(false);
  useEffect(() => {
    let alive = true;
    setError(false);
    api
      .cashflow(persona.company.inn)
      .then((dto) => {
        if (!alive) return;
        const forecast = fromDto(dto);
        setState({
          inn: persona.company.inn,
          forecast,
          // История кончается вчерашним днём с остатком на сегодня (CashflowForecaster)
          balanceToday: forecast.history.at(-1)?.balance ?? 0,
          radar: dto.radarOffer ? { amount: dto.radarOffer.amount } : null,
          activeOverdraft: dto.activeOverdraft ? { amount: dto.activeOverdraft.amount, number: dto.activeOverdraft.number } : null,
          coverage: dto.coverage ?? null,
        });
      })
      .catch(() => alive && setError(true));
    return () => {
      alive = false;
    };
  }, [persona.company.inn]);
  const fresh = state?.inn === persona.company.inn ? state : null;
  return {
    forecast: fresh?.forecast ?? null,
    balanceToday: fresh?.balanceToday ?? null,
    radar: fresh ? fresh.radar : undefined,
    // undefined — прогноз ещё грузится, null — овердрафта нет
    activeOverdraft: fresh ? fresh.activeOverdraft : undefined,
    /** Какую часть разрыва закрывает действующий овердрафт; null — закрывать нечего */
    coverage: fresh?.coverage ?? null,
    error,
  };
}

/** Профиль компании из API: ЕГРЮЛ, возраст бизнеса, видит ли банк обороты, средние поступления в месяц */
export function useCompanyProfile() {
  const { persona } = usePersona();
  const [profile, setProfile] = useState<{ inn: string; data: CompanyProfileDto } | null>(null);
  useEffect(() => {
    let alive = true;
    api
      .companyProfile(persona.company.inn)
      .then((data) => alive && setProfile({ inn: persona.company.inn, data }))
      .catch(() => alive && setProfile(null));
    return () => {
      alive = false;
    };
  }, [persona.company.inn]);
  return profile?.inn === persona.company.inn ? profile.data : null;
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
