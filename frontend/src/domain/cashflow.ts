import type { CashflowDto } from '../api/client';

// Прогноз денежного потока считает только банк (CashflowForecaster на бэкенде) — фронт его показывает.

export interface DayPoint {
  date: Date;
  balance: number;
  forecast: boolean;
  /** Платежи этого дня: «Аренда: −250 000 ₽» */
  payments: string[];
}

export interface CashGap {
  /** Расходы стабильно выше поступлений: овердрафт такой минус не закроет */
  structural: boolean;
  /** Когда остаток вернётся в плюс после худшей точки */
  recoveryDate: Date | null;
  /** Первый день в минусе */
  date: Date;
  /** Самый глубокий минус — его и показывает шапка, и отмечает график */
  troughDate: Date;
  daysAhead: number;
  amount: number; // сколько не хватит в худшей точке, > 0
  causes: Array<{ name: string; amount: number }>;
  suggestedLimit: number;
}

export interface CashflowForecast {
  history: DayPoint[];
  forecast: DayPoint[];
  gap: CashGap | null;
  averageMonthlyTurnover: number;
}

const day = (iso: string) => new Date(`${iso}T00:00:00`);

export function fromDto(dto: CashflowDto): CashflowForecast {
  const toPoint = (p: CashflowDto['points'][number]): DayPoint => ({ date: day(p.date), balance: p.balance, forecast: p.isForecast, payments: p.payments });
  const g = dto.gap;
  return {
    history: dto.points.filter((p) => !p.isForecast).map(toPoint),
    forecast: dto.points.filter((p) => p.isForecast).map(toPoint),
    gap: g
      ? {
          date: day(g.date),
          troughDate: day(g.troughDate ?? g.date),
          daysAhead: g.daysAhead,
          amount: g.amount,
          causes: g.causes,
          suggestedLimit: g.suggestedLimit,
          structural: g.structural,
          recoveryDate: g.recoveryDate ? day(g.recoveryDate) : null,
        }
      : null,
    averageMonthlyTurnover: dto.averageMonthlyTurnover,
  };
}
