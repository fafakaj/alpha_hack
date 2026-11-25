import { describe, expect, it } from 'vitest';
import type { LoanOperationDto } from '../src/shared/api/loans';
import { actionOf, foldPenalties, formatDay, parseMoney, paymentProblem, planProblem } from '../src/shared/domain/loans';

const op = (no: number, kind: LoanOperationDto['kind'], businessDate: string, amount: number): LoanOperationDto => ({
  no, kind, businessDate, amount, at: '', principal: 0, interest: 0, fee: 0, penalty: kind === 'PENALTY' ? amount : 0, actor: '', id: String(no), canReverse: false,
});

describe('J3: платёж', () => {
  it('сумму можно ввести с пробелами, запятой или точкой', () => {
    expect([parseMoney('12 345,60'), parseMoney('12345.6'), parseMoney('100 ₽')]).toEqual([12345.6, 12345.6, 100]);
    expect(['', 'абв', '-5', '1,234', '1e5'].map(parseMoney)).toEqual([null, null, null, null, null]);
  });
  it('нельзя внести ноль и больше всего долга', () => {
    expect(paymentProblem(0, 100)).not.toBeNull();
    expect(paymentProblem(100.01, 100)).toContain('до 100,00');
    expect(paymentProblem(100, 100)).toBeNull();
  });
});

describe('J3: журнал', () => {
  it('дата не зависит от часового пояса', () => expect(formatDay('2026-12-25')).toBe('25.12.2026'));
  it('подряд идущие пени — одна строка, платёж их разрывает', () => {
    const rows = foldPenalties([op(5, 'PENALTY', '2027-01-05', 3), op(4, 'PENALTY', '2027-01-04', 2), op(3, 'PAYMENT', '2027-01-03', 10), op(2, 'PENALTY', '2027-01-02', 1)]);
    expect(rows.map((r) => [r.kind, r.days, r.amount, r.from])).toEqual([
      ['PENALTY', 2, 5, '2027-01-04'],
      ['PAYMENT', 1, 10, '2027-01-03'],
      ['PENALTY', 1, 1, '2027-01-02'],
    ]);
  });
});

describe('J2: план траншей', () => {
  const t = (no: number, amount: number, month: number) => ({ no, amount, month, purpose: 'этап', document: 'Акт' });
  it('сумма, порядок, минимум и срок выборки', () => {
    expect(planProblem([t(1, 20, 0), t(2, 10, 3)], 30, 5)).toBeNull();
    expect(planProblem([t(1, 20, 0), t(2, 10, 3)], 31, 5)).toContain('а кредит');
    expect(planProblem([t(1, 28, 0), t(2, 2, 3)], 30, 5)).toContain('Транш 2');
    expect(planProblem([t(1, 20, 0), t(2, 10, 0)], 30, 5)).toContain('через сколько');
    expect(planProblem([t(1, 10, 0), t(2, 10, 3), t(3, 10, 3)], 30, 5)).toContain('позже');
    expect(planProblem([t(1, 20, 0), t(2, 10, 13)], 30, 5)).toContain('12 месяцев');
    expect(planProblem([t(1, 20, 0), { ...t(2, 10, 3), document: ' ' }], 30, 5, 12)).toContain('документ');
    expect(planProblem([t(1, 20, 0), { ...t(2, 10, 3), purpose: ' ' }], 30, 5)).toContain('цель');
  });
});

describe('F3: действия с причиной', () => {
  it('чужого действия в списке нет', () => expect(actionOf([{ code: 'PAY', allowed: true }], 'REVERSE')).toBeUndefined());
});

describe('J3: ежедневные проценты овердрафта', () => {
  it('подряд идущие дни — одна строка', () => {
    const day = (no: number, date: string) => ({ ...op(no, 'ACCRUAL', date, 1.1), interest: 1.1 });
    const rows = foldPenalties([day(3, '2027-01-03'), day(2, '2027-01-02'), day(1, '2026-12-20')]);
    expect(rows.map((r) => [r.days, r.amount])).toEqual([[2, 2.2], [1, 1.1]]);
  });
});
