import { describe, expect, it } from 'vitest';
import { adviceRecord, sameTranchePlan } from '../src/shared/domain/loans';
import type { TrancheAdvice } from '../src/shared/api/loans';

const plan = [
  { no: 1, amount: 6_000_000, month: 0, purpose: 'Оборудование', document: 'Договор' },
  { no: 2, amount: 4_000_000, month: 3, purpose: 'Монтаж', document: 'Акт' },
];
const advice: TrancheAdvice = {
  advice: 'PARTS', plan, isExample: true, interestSingle: 280_000, interestParts: 200_000,
  undrawnFee: 8_000, benefit: 72_000, reasons: [],
};

describe('J2-R20. Исход совета при подаче', () => {
  it('учитывает план с подтверждёнными клиентом датами как принятый', () => {
    const entered = plan.map(row => ({ ...row }));
    expect(adviceRecord(advice, entered, !sameTranchePlan(entered, plan))?.choice).toBe('APPLIED');
  });
  it('J2-R19. Сохраняет условия расчёта, даже если клиент изменил план', () => {
    const inputs = { rate: 0.17, date: '2026-11-25', needAllNow: false, plan };
    const edited = [plan[0], { ...plan[1], month: 4 }];
    const record = adviceRecord({ ...advice, inputs }, edited, true);
    expect(record?.inputs).toEqual(inputs);
    expect(record?.choice).toBe('CHANGED');
  });
  it('учитывает изменение даты отдельно от принятия', () => {
    const edited = [plan[0], { ...plan[1], month: 4 }];
    expect(adviceRecord(advice, edited, !sameTranchePlan(edited, plan))?.choice).toBe('CHANGED');
  });
  it('сохраняет причину выбора одной суммы вместо частей', () => {
    expect(adviceRecord(advice, null, false, '  Расчёт по договору сразу  ')).toEqual({
      advice: 'PARTS', choice: 'DECLINED', benefit: 72_000, reason: 'Расчёт по договору сразу',
    });
  });
});
