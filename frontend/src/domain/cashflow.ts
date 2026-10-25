import type { Industry, Persona, RecurringPayment } from './types';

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

export interface CashflowForecast {
  history: DayPoint[];
  forecast: DayPoint[];
  gap: CashGap | null;
  monthlyTurnover: number[]; // поступления за последние 12 месяцев, от старых к новым
}

const HISTORY_DAYS = 60;
const FORECAST_DAYS = 60;
const DAY = 86_400_000;

/** Детерминированный ГПСЧ, чтобы у персонажа всегда была одна и та же история */
function mulberry32(seed: number): () => number {
  let a = seed;
  return () => {
    a = (a + 0x6d2b79f5) | 0;
    let t = Math.imul(a ^ (a >>> 15), 1 | a);
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

function seedOf(text: string): number {
  let h = 2166136261;
  for (const ch of text) h = Math.imul(h ^ ch.charCodeAt(0), 16777619);
  return h >>> 0;
}

function weekdayFactor(industry: Industry, date: Date): number {
  const weekend = date.getDay() === 0 || date.getDay() === 6;
  if (industry === 'horeca' || industry === 'retail') return weekend ? 1.35 : 0.86;
  return weekend ? 0.35 : 1.26;
}

function startOfDay(d: Date): Date {
  return new Date(d.getFullYear(), d.getMonth(), d.getDate());
}

export function expectedIncome(persona: Persona, date: Date): number {
  const { cash, company } = persona;
  return cash.avgDailyIncome * cash.seasonality[date.getMonth()] * weekdayFactor(company.industry, date);
}

function paymentsOn(persona: Persona, date: Date): RecurringPayment[] {
  return persona.cash.recurring.filter(
    (p) => p.dayOfMonth === date.getDate() && (!p.months || p.months.includes(date.getMonth())),
  );
}

export function buildForecast(persona: Persona, today: Date = new Date()): CashflowForecast {
  // Ключ — ИНН, как на бэкенде (CashflowForecaster): фронт и бэк видят одинаковые цифры
  const rnd = mulberry32(seedOf(persona.company.inn));
  const day0 = startOfDay(today);

  // История: сначала считаем движения, потом сдвигаем так, чтобы сегодня был известный остаток
  const raw: DayPoint[] = [];
  let running = 0;
  for (let i = HISTORY_DAYS; i >= 1; i--) {
    const date = new Date(day0.getTime() - i * DAY);
    const income = expectedIncome(persona, date) * (1 + (rnd() * 2 - 1) * persona.cash.noise);
    const outflows = paymentsOn(persona, date);
    running += income - outflows.reduce((s, p) => s + p.amount, 0);
    raw.push({ date, balance: running, income, outflows, forecast: false });
  }
  const shift = persona.cash.balanceToday - running;
  const history = raw.map((p) => ({ ...p, balance: p.balance + shift }));

  // Прогноз: ожидаемые поступления по сезонности и дню недели + известные регулярные платежи
  const forecast: DayPoint[] = [];
  let balance = persona.cash.balanceToday;
  for (let i = 1; i <= FORECAST_DAYS; i++) {
    const date = new Date(day0.getTime() + i * DAY);
    const income = expectedIncome(persona, date);
    const outflows = paymentsOn(persona, date);
    balance += income - outflows.reduce((s, p) => s + p.amount, 0);
    forecast.push({ date, balance, income, outflows, forecast: true });
  }

  const monthlyTurnover = Array.from({ length: 12 }, (_, k) => {
    const month = new Date(day0.getFullYear(), day0.getMonth() - 12 + k, 15);
    const base = persona.cash.avgDailyIncome * 30.4 * persona.cash.seasonality[month.getMonth()];
    return base * (1 + (rnd() * 2 - 1) * persona.cash.noise * 0.5);
  });

  return { history, forecast, gap: detectGap(forecast, day0), monthlyTurnover };
}

function detectGap(forecast: DayPoint[], day0: Date): CashGap | null {
  const firstNegative = forecast.find((p) => p.balance < 0);
  if (!firstNegative) return null;
  // Глубина разрыва — минимум в окне 10 дней после первого ухода в минус
  const window = forecast.filter(
    (p) => p.date >= firstNegative.date && p.date.getTime() <= firstNegative.date.getTime() + 10 * DAY,
  );
  const trough = Math.min(...window.map((p) => p.balance));
  const causes = forecast
    .filter((p) => p.date.getTime() > firstNegative.date.getTime() - 6 * DAY && p.date <= firstNegative.date)
    .flatMap((p) => p.outflows);
  const amount = -trough;
  return {
    date: firstNegative.date,
    daysAhead: Math.round((firstNegative.date.getTime() - day0.getTime()) / DAY),
    amount,
    causes,
    suggestedLimit: Math.ceil((amount * 1.2) / 50_000) * 50_000,
  };
}

export function averageMonthlyTurnover(f: CashflowForecast): number {
  return f.monthlyTurnover.reduce((s, v) => s + v, 0) / f.monthlyTurnover.length;
}
