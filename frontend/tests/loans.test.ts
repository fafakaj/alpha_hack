import { describe, expect, it } from 'vitest';
import type { LoanOperationDto } from '../src/shared/api/loans';
import { actionOf, foldPenalties, formatDay, parseMoney, paymentProblem, planChangeProblem, planProblem, scalePlan } from '../src/shared/domain/loans';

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
  const t = (no: number, amount: number, month: number) => ({ no, amount, month, purpose: 'этап', document: '' });
  it('сумма, порядок, минимум и срок выборки', () => {
    expect(planProblem([t(1, 20, 0), t(2, 10, 3)], 30, 5)).toBeNull();
    expect(planProblem([t(1, 20, 0), t(2, 10, 3)], 31, 5)).toContain('а кредит');
    expect(planProblem([t(1, 28, 0), t(2, 2, 3)], 30, 5)).toContain('Транш 2');
    expect(planProblem([t(1, 20, 0), t(2, 10, 0)], 30, 5)).toContain('через сколько');
    expect(planProblem([t(1, 10, 0), t(2, 10, 3), t(3, 10, 3)], 30, 5)).toContain('позже');
    expect(planProblem([t(1, 20, 0), t(2, 10, 13)], 30, 5)).toContain('12 месяцев');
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

describe('J2-R2: план траншей в контроферте', () => {
  const plan = [
    { no: 1, amount: 20_000_000, month: 0, purpose: 'Фундамент', document: 'Договор' },
    { no: 2, amount: 25_000_000, month: 4, purpose: 'Стены', document: 'Акт' },
  ];

  it('доли сохраняются, сумма сходится до рубля', () => {
    const scaled = scalePlan(plan, 45_000_000, 30_000_001, 'Стройка');
    expect(scaled.reduce((s, t) => s + t.amount, 0)).toBe(30_000_001);
    expect(scaled[0]).toMatchObject({ amount: 13_333_334, month: 0, purpose: 'Фундамент' });
    expect(planProblem(scaled, 30_000_001, 1_000_000)).toBeNull();
  });

  it('плана не было — дату второго транша система не придумывает', () => {
    expect(planProblem(scalePlan(undefined, 45_000_000, 30_000_000, 'Стройка'), 30_000_000, 1_000_000)).toMatch(/через сколько месяцев/);
  });
});

describe('J2-R12: изменение плана после подписания', () => {
  const lines = [
    { no: 2, amount: 12_000_000, plannedOn: '2027-03-24', purpose: 'Монтаж', document: '' },
    { no: 3, amount: 13_000_000, plannedOn: '2027-07-24', purpose: 'Пуск', document: '' },
  ];
  const check = (l = lines) => planChangeProblem(l, 25_000_000, '2026-11-24', '2027-11-24');

  it('верный план можно отправить', () => expect(check()).toBeNull());
  it('сумма договора не меняется', () => expect(check([lines[0], { ...lines[1], amount: 14_000_000 }])).toMatch(/должна остаться/));
  it('дата прошла, не по порядку, после периода выборки', () => {
    expect(check([{ ...lines[0], plannedOn: '2026-11-24' }, lines[1]])).toMatch(/позже 24\.11\.2026/);
    expect(check([lines[0], { ...lines[1], plannedOn: '2027-03-24' }])).toMatch(/позже предыдущего/);
    expect(check([lines[0], { ...lines[1], plannedOn: '2027-12-01' }])).toMatch(/до 24\.11\.2027/);
  });
});
