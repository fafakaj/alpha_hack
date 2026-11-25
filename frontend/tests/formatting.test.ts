import { expect, it } from 'vitest';
import { formatPercent, formatRub, formatRubShort, monthsWord } from '../src/shared/domain/money';
import { assertCanMove, canMove, stageIndex } from '../src/shared/domain/status';

it('J15-R3: в решении видны сумма, знак и процентная ставка', () => {
  expect(formatRub(1250.9).replace(/\s/g, ' ')).toBe('1 251 ₽');
  expect(formatRubShort(1_250_000)).toBe('1,25 млн ₽');
  expect(formatRubShort(-25_000)).toBe('−25 тыс. ₽');
  expect(formatRubShort(900)).toBe('900 ₽');
  expect(formatPercent(0.175)).toBe('17,5%');
});

it.each([[1, 'месяц'], [2, 'месяца'], [11, 'месяцев'], [21, 'месяц'], [114, 'месяцев']] as const)(
  'J15-R3: срок %i отображается в форме «%s»', (n, word) => expect(monthsWord(n)).toBe(word),
);

it('J15-R3: черновик до подтверждения не попадает в банковский трекер', () => {
  expect(stageIndex('DRAFT')).toBe(-1);
  expect(stageIndex('AWAITING_CLIENT')).toBe(-1);
  expect(canMove('AWAITING_CLIENT', 'SUBMITTED')).toBe(true);
  expect(() => assertCanMove('DRAFT', 'DISBURSED')).toThrow();
  expect(stageIndex('DISBURSED')).toBeGreaterThan(stageIndex('SIGNING'));
});
