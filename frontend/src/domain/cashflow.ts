// Типы прогноза денежного потока. Сам прогноз считает сервер (CashflowForecaster), фронт получает его из API.
import type { RecurringPayment } from './types';

export interface DayPoint {
  date: Date;
  balance: number;
  income: number;
  outflows: RecurringPayment[];
  forecast: boolean;
}

export interface CashGap {
  /** Расходы стабильно выше поступлений: овердрафт такой минус не закроет */
  structural?: boolean;
  /** Когда остаток вернётся в плюс после худшей точки */
  recoveryDate?: Date | null;
  date: Date;
  daysAhead: number;
  amount: number; // сколько не хватит, > 0
  causes: RecurringPayment[];
  suggestedLimit: number;
}

/**
 * Худший день прогноза — та же точка API, что на графике. При разрыве её остаток равен −gap.amount,
 * а gap.date — день, когда остаток уходит в минус (он раньше худшего дня или совпадает с ним).
 */
export function lowestPoint(data: CashflowForecast): DayPoint | null {
  return data.forecast.reduce<DayPoint | null>((low, p) => (low === null || p.balance < low.balance ? p : low), null);
}

export interface CashflowForecast {
  history: DayPoint[];
  forecast: DayPoint[];
  gap: CashGap | null;
  monthlyTurnover: number[]; // поступления за последние 12 месяцев, от старых к новым
}
