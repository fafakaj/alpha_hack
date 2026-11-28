import type { AvailableAction, Behaviour, LoanOperationDto, LoanStatus, PaymentState, PlannedTranche, TrancheAdvice, TrancheAdviceRecord, TrancheStatus } from '../api/loans';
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
  ACCOUNT_INCOME: 'Поступление на счёт',
  REFUND: 'Возврат переплаты',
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
  return /^\d+(\.\d{1,2})?$/.test(clean) && Number.isFinite(Number(clean)) ? Number(clean) : null;
}

/** Почему платёж нельзя отправить; null — можно */
export function paymentProblem(amount: number | null, max: number): string | null {
  if (amount === null || amount <= 0) return 'Введите сумму в рублях, копейки — через запятую';
  return amount > max ? `Больше, чем нужно, чтобы закрыть долг: можно внести до ${formatMoney(max)}` : null;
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
export function planProblem(plan: PlannedTranche[], amount: number, minTranche: number, termMonths?: number): string | null {
  if (plan.length < 2 || plan.length > 4) return "Укажите от двух до четырёх траншей";
  if (plan.some((t, i) => t.no !== i + 1 || !Number.isInteger(t.month)) || plan[0].month !== 0) return "Проверьте номера и месяцы траншей";
  const small = plan.find((t) => t.amount < minTranche);
  if (small) return `Транш ${small.no}: не меньше ${formatMoney(minTranche)}`;
  const total = plan.reduce((sum, t) => sum + t.amount, 0);
  if (total !== amount) return `Сумма траншей ${formatMoney(total)}, а кредит — ${formatMoney(amount)}`;
  // Даты этапов вводит клиент: система их не придумывает (J2-R15)
  const noDate = plan.find((t, i) => i > 0 && !(t.month > 0));
  if (noDate) return `Укажите, через сколько месяцев нужен транш ${noDate.no}`;
  if (plan.some((t, i) => i > 0 && t.month <= plan[i - 1].month)) return 'Каждый следующий транш — позже предыдущего';
  if (plan.some((t) => t.month > 12)) return 'Выбрать деньги нужно за 12 месяцев';
  if (termMonths !== undefined && plan.some(t => t.month >= termMonths)) return 'Последний транш нужен раньше окончания кредита';
  if (plan.some((t) => !t.purpose.trim())) return 'У каждого транша должна быть цель';
  const missing = plan.find(t => !t.document?.trim());
  if (missing) return `Укажите документ для транша ${missing.no}`;
  return null;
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

/** Сравниваем с показанным образцом после того, как пользователь сам укажет даты. */
export function sameTranchePlan(plan: PlannedTranche[], suggested: PlannedTranche[]): boolean {
  return plan.length === suggested.length && plan.every((row, index) => {
    const other = suggested[index];
    return row.no === other.no && row.amount === other.amount && row.month === other.month
      && row.purpose.trim() === other.purpose.trim() && row.document.trim() === other.document.trim();
  });
}

export function adviceRecord(advice: TrancheAdvice | undefined, plan: PlannedTranche[] | null, changed = false, reason = ''): TrancheAdviceRecord | undefined {
  if (!advice) return undefined;
  const followed = advice.advice === 'EITHER' || (advice.advice === 'PARTS') === (plan !== null);
  const choice = followed ? (plan && changed ? 'CHANGED' : 'APPLIED') : 'DECLINED';
  return { advice: advice.advice, benefit: advice.benefit, ...(advice.inputs && { inputs: advice.inputs }), choice, reason: choice === 'DECLINED' ? reason.trim() || undefined : undefined };
}
