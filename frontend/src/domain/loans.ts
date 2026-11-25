import type { Behaviour, LoanOperationDto, LoanStatus, PaymentState } from '../api/loans';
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

export const companyName = (inn: string) => PERSONAS.find((p) => p.company.inn === inn)?.shortName ?? `ИНН ${inn}`;

/** Подряд идущие пени сворачиваем в одну строку: за месяц просрочки их тридцать */
export interface OperationRow extends LoanOperationDto {
  /** Первый день свёрнутого периода */
  from: string;
  days: number;
}

export function foldPenalties(operations: LoanOperationDto[]): OperationRow[] {
  const rows: OperationRow[] = [];
  for (const o of operations) {
    const last = rows[rows.length - 1];
    if (o.kind === 'PENALTY' && last?.kind === 'PENALTY') {
      last.amount += o.amount;
      last.penalty += o.penalty;
      last.from = o.businessDate;
      last.days += 1;
    } else rows.push({ ...o, from: o.businessDate, days: 1 });
  }
  return rows;
}
