import type { PlanChangeLine } from '../api/loans';
import type { AvailableAction, Behaviour, LoanOperationDto, LoanStatus, PaymentState, PlannedTranche, TrancheStatus } from '../api/loans';
import { PERSONAS } from './personas';
import type { StatusTone } from './status';

export const LOAN_STATUS: Record<LoanStatus, { label: string; tone: StatusTone }> = {
  ACTIVE: { label: 'Действует', tone: 'green' },
  OVERDUE: { label: 'Просрочка', tone: 'orange' },
  RESTRUCTURED: { label: 'Новый график', tone: 'blue' },
  DEFAULT: { label: 'Дефолт', tone: 'red' },
  CLOSED: { label: 'Закрыт', tone: 'grey' },
};

export const PAYMENT_STATE: Record<PaymentState, { label: string; tone: StatusTone }> = {
  PLANNED: { label: 'По графику', tone: 'grey' },
  DUE: { label: 'Сегодня', tone: 'blue' },
  OVERDUE: { label: 'Просрочен', tone: 'red' },
  PAID: { label: 'Оплачен', tone: 'green' },
};

export const OPERATION_LABEL: Record<LoanOperationDto['kind'], string> = {
  DISBURSEMENT: 'Выдача',
  ACCRUAL: 'Начислено по графику',
  PENALTY: 'Пени',
  PAYMENT: 'Платёж',
  ADVANCE_APPLIED: 'Зачтён аванс',
  EARLY_REPAYMENT: 'Досрочное погашение',
  DRAW: 'Занято из лимита',
  REVERSAL: 'Сторно',
};

export const BEHAVIOUR_LABEL: Record<Behaviour, string> = { PAY: 'Платит всё', MISS: 'Не платит', PARTIAL: 'Платит половину' };

const money = new Intl.NumberFormat('ru-RU', { minimumFractionDigits: 2, maximumFractionDigits: 2 });

/** До копейки: у платежа и остатка копейки важны */
export const formatMoney = (value: number) => `${money.format(value)} ₽`;

/** «2026-12-25» → «25.12.2026» без часовых поясов */
export const formatDay = (iso: string) => iso.split('-').reverse().join('.');

/** «12 345,60» и «12345.6» → 12345.6; null — не сумма */
export function parseMoney(text: string): number | null {
  const clean = text.replace(/[\s₽]/g, '').replace(',', '.');
  return /^\d+(\.\d{1,2})?$/.test(clean) ? Number(clean) : null;
}

/** Почему платёж нельзя отправить; null — можно */
export function paymentProblem(amount: number | null, max: number): string | null {
  if (amount === null || amount <= 0) return 'Введите сумму в рублях, копейки — через запятую';
  return amount > max ? `Больше всего долга по графику: можно внести до ${formatMoney(max)}` : null;
}

/** Действие по коду; undefined — этой роли не положено */
export const actionOf = (actions: AvailableAction[], code: AvailableAction['code']) => actions.find((a) => a.code === code);

export const SIGNAL_LABEL: Record<string, string> = {
  INCOME_DROP: 'Поступления упали',
  SHORT_FOR_PAYMENT: 'Не хватит на платёж',
  PARTIAL_PAYMENT: 'Платёж частично',
  REPEATED_DELAY: 'Повторная задержка',
  COVENANT_TURNOVER: 'Обороты ниже уровня',
};

export const TRANCHE_STATUS: Record<TrancheStatus, { label: string; tone: StatusTone }> = {
  PLANNED: { label: 'По плану', tone: 'grey' },
  REQUESTED: { label: 'На решении', tone: 'blue' },
  NEED_INFO: { label: 'Нужен документ', tone: 'orange' },
  APPROVED: { label: 'Одобрен', tone: 'blue' },
  DISBURSED: { label: 'Выдан', tone: 'green' },
  DECLINED: { label: 'Отклонён', tone: 'red' },
  CANCELLED: { label: 'Отказались', tone: 'grey' },
  EXPIRED: { label: 'Срок прошёл', tone: 'grey' },
};

/** Почему план траншей сервер не примет; null — похоже на верный. Окончательно проверяет сервер */
export function planProblem(plan: PlannedTranche[], amount: number, minTranche: number): string | null {
  const small = plan.find((t) => t.amount < minTranche);
  if (small) return `Транш ${small.no}: не меньше ${formatMoney(minTranche)}`;
  const total = plan.reduce((sum, t) => sum + t.amount, 0);
  if (total !== amount) return `Сумма траншей ${formatMoney(total)}, а кредит — ${formatMoney(amount)}`;
  // Даты этапов вводит клиент: система их не придумывает (J2-R15)
  const noDate = plan.find((t, i) => i > 0 && !(t.month > 0));
  if (noDate) return `Укажите, через сколько месяцев нужен транш ${noDate.no}`;
  if (plan.some((t, i) => i > 0 && t.month <= plan[i - 1].month)) return 'Каждый следующий транш — позже предыдущего';
  if (plan.some((t) => t.month > 12)) return 'Выбрать деньги нужно за 12 месяцев';
  if (plan.some((t) => !t.purpose.trim())) return 'У каждого транша должна быть цель';
  return null;
}

/** Почему новый план нельзя отправить аналитику; те же правила проверит сервер */
export function planChangeProblem(lines: PlanChangeLine[], total: number, today: string, drawdownEnd: string | undefined): string | null {
  const sum = lines.reduce((s, l) => s + l.amount, 0);
  if (sum !== total) return `Сумма невыданных траншей должна остаться ${formatMoney(total)}, сейчас ${formatMoney(sum)}`;
  for (const [i, line] of lines.entries()) {
    if (!line.plannedOn || line.plannedOn <= today) return `Транш ${line.no}: дата — позже ${formatDay(today)}`;
    if (i > 0 && line.plannedOn <= lines[i - 1].plannedOn) return `Транш ${line.no} должен идти позже предыдущего`;
    if (drawdownEnd && line.plannedOn > drawdownEnd) return `Выбрать деньги нужно до ${formatDay(drawdownEnd)}`;
    if (!line.purpose.trim()) return 'У каждого транша должна быть цель';
  }
  return null;
}

/** План под новую сумму: прежние доли, суммы до рубля, остаток — в последний транш. Плана не было — два равных, дату второго введёт человек */
export function scalePlan(plan: PlannedTranche[] | undefined | null, from: number, to: number, purpose: string): PlannedTranche[] {
  const base: PlannedTranche[] = plan?.length
    ? plan
    : [1, 2].map((no) => ({ no, amount: from / 2, month: 0, purpose, document: no === 1 ? '' : 'Акт по этапу' }));
  let left = to;
  return base.map((t, i) => {
    const amount = i === base.length - 1 ? left : Math.round((to * t.amount) / from);
    left -= amount;
    return { ...t, amount };
  });
}

/** Скачать файл, полученный под токеном */
export function saveBlob(blob: Blob, name: string) {
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = name;
  a.click();
  URL.revokeObjectURL(url);
}

export const companyName = (inn: string) => PERSONAS.find((p) => p.company.inn === inn)?.shortName ?? `ИНН ${inn}`;

/** Подряд идущие пени сворачиваем в одну строку: за месяц просрочки их тридцать */
export interface OperationRow extends LoanOperationDto {
  /** Первый день свёрнутого периода */
  from: string;
  days: number;
}

const round = (v: number) => Math.round(v * 100) / 100;
const nextDay = (iso: string) => new Date(Date.parse(`${iso}T00:00:00Z`) + 86_400_000).toISOString().slice(0, 10);

export function foldPenalties(operations: LoanOperationDto[]): OperationRow[] {
  const rows: OperationRow[] = [];
  for (const o of operations) {
    const last = rows[rows.length - 1];
    // Пени и ежедневные проценты овердрафта сворачиваем; начисления по графику (с платой) — нет
    const daily = o.kind === 'PENALTY' || (o.kind === 'ACCRUAL' && o.interest > 0 && o.fee === 0 && last?.kind === 'ACCRUAL' && last.fee === 0 && nextDay(o.businessDate) === last.from);
    if (daily && last?.kind === o.kind) {
      last.amount = round(last.amount + o.amount);
      last.penalty = round(last.penalty + o.penalty);
      last.interest = round(last.interest + o.interest);
      last.from = o.businessDate;
      last.days += 1;
    } else rows.push({ ...o, from: o.businessDate, days: 1 });
  }
  return rows;
}
