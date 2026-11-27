// Пометка жюри J16: правила экранов. Номер бага — в имени теста, числа «до» — в docs/jury/J16.md
import { readFileSync, readdirSync } from 'node:fs';
import { join } from 'node:path';
import { describe, expect, it } from 'vitest';
import { amountPinned, applyChoices, counterOfferHint, draftFor, gapCoverageText, sliderStep, sliderTop, validValue } from '../src/shared/domain/calculator';
import type { CreditProduct, Decision, Offer } from '../src/shared/domain/types';

const product = (p: Partial<CreditProduct>): CreditProduct => ({ id: 'overdraft', minAmount: 100_000, maxAmount: 20_000_000, minTerm: 12, maxTerm: 12, ...p }) as CreditProduct;
const overdraft = product({});
const growth = product({ id: 'growth', minAmount: 1_000_000, maxAmount: 30_000_000, minTerm: 12, maxTerm: 60 });
const demo = { productId: 'growth' as const, amount: 25_000_000, termMonths: 36, purpose: '' };
const offer = (amount: number, termMonths = 12): Offer => ({ amount, termMonths, rate: 0.25, monthlyPayment: 0, overpayment: 0 });
const decision = (d: Partial<Decision>): Decision => ({ outcome: 'APPROVED', limit: 0, alternatives: [], advice: [], ...d }) as Decision;

describe('J16, баг 2: «разрыв закрыт»', () => {
  it('разрыва не было — фразы нет', () => expect(gapCoverageText(null)).toBeNull());
  it('лимит закрывает разрыв', () => expect(gapCoverageText({ gap: 400_000, covered: 400_000, full: true })).toContain('закрывает'));
  it('лимит закрывает часть', () => expect(gapCoverageText({ gap: 400_000, covered: 100_000, full: false })).toMatch(/закроет 100 тыс\. ₽ из .* 400 тыс\. ₽/));
});

describe('J16, баг 3: обещание сдвинуть платёж', () => {
  it('в интерфейсе его нет, пока нет механизма (J3-R13)', () => {
    const files = (dir: string): string[] => readdirSync(dir, { withFileTypes: true }).flatMap((e) => (e.isDirectory() ? files(join(dir, e.name)) : [join(dir, e.name)]));
    const promising = files('src').filter((f) => /предупредим заранее|сдвинуть платёж/.test(readFileSync(f, 'utf8')));
    expect(promising).toEqual([]);
  });
});

describe('J16, баг 6: сумма заявки = сумме на кнопке', () => {
  it('ввели 5 млн, банк предлагает 1,2 млн, решает аналитик — две кнопки с суммами', () => {
    const choices = applyChoices(decision({ outcome: 'MANUAL_REVIEW', offer: offer(1_200_000) }), { amount: 5_000_000, termMonths: 12 });
    expect(choices.map((c) => [c.label, c.amount])).toEqual([
      ['Оформить 1,2 млн ₽', 1_200_000],
      ['Подать на 5 млн ₽ — решит аналитик', 5_000_000],
    ]);
  });
  it('контроферта — одна кнопка с предложенной суммой и сроком', () => {
    expect(applyChoices(decision({ outcome: 'COUNTER_OFFER', offer: offer(500_000) }), { amount: 600_000, termMonths: 12 })).toMatchObject([{ label: 'Оформить 500 тыс. ₽', amount: 500_000 }]);
    expect(applyChoices(decision({ outcome: 'COUNTER_OFFER', offer: offer(5_000_000, 48) }), { amount: 9_000_000, termMonths: 36 })[0].label).toBe('Оформить 5 млн ₽ на 48 мес.');
  });
  it('одобрено и заявка у аналитика на запрошенную сумму', () => {
    expect(applyChoices(decision({ offer: offer(500_000) }), { amount: 500_000, termMonths: 12 })[0].label).toBe('Оформить 500 тыс. ₽');
    expect(applyChoices(decision({ outcome: 'MANUAL_REVIEW', offer: offer(5_000_000) }), { amount: 5_000_000, termMonths: 12 })).toMatchObject([
      { label: 'Подать на 5 млн ₽ — решит аналитик', amount: 5_000_000 },
    ]);
  });
  it('отказ — кнопки нет, отказ без выписки — подать с выпиской', () => {
    expect(applyChoices(decision({ outcome: 'REJECTED' }), { amount: 500_000, termMonths: 12 })).toEqual([]);
    expect(applyChoices(decision({ outcome: 'REJECTED', needsStatement: true }), { amount: 500_000, termMonths: 12 })[0].label).toBe('Подать на 500 тыс. ₽ с выпиской');
  });
});

describe('J16, баг 7: верх ползунка', () => {
  it('кофейня: лимит 500 тыс. — верх 500 тыс., а не 20 млн', () => expect(sliderTop(overdraft, 500_000)).toBe(500_000));
  it('нет лимита или он не больше минимума — шкала продукта', () => {
    expect(sliderTop(overdraft, undefined)).toBe(20_000_000);
    expect(sliderTop(overdraft, 0)).toBe(20_000_000);
    expect(sliderTop(overdraft, 100_000)).toBe(20_000_000);
  });
  it('шаг подходит шкале', () => expect([sliderStep(500_000), sliderStep(8_000_000), sliderStep(150_000_000)]).toEqual([50_000, 100_000, 1_000_000]));
});

describe('J16, баг 8: ввод — свой у каждого продукта', () => {
  it('овердрафт → «Развитие»: срок и сумма продукта, а не овердрафта', () => {
    expect(draftFor({ overdraft: { amount: 20_000_000, term: 12 } }, growth, demo)).toEqual({ amount: 25_000_000, term: 36 });
  });
  it('возврат к продукту помнит введённое', () => {
    expect(draftFor({ growth: { amount: 3_000_000, term: 24 } }, growth, demo)).toEqual({ amount: 3_000_000, term: 24 });
  });
});

describe('J16, баг 11: причина контроферты', () => {
  it('называет фактическое ограничение', () => {
    expect(counterOfferHint(decision({ limitReason: { code: 'TURNOVER', text: 'лимит овердрафта — до 30% месячного оборота' } }))).toBe('Сумму ограничивает лимит овердрафта — до 30% месячного оборота');
  });
});

describe('J16-R3: ввод', () => {
  it('пусто, ноль, отрицательное, дробное, очень большое', () => {
    expect(validValue('', 100_000, 20_000_000)).toBe(100_000);
    expect(validValue(0, 100_000, 20_000_000)).toBe(100_000);
    expect(validValue(-5, 100_000, 20_000_000)).toBe(100_000);
    expect(validValue(NaN, 100_000, 20_000_000)).toBe(100_000);
    expect(validValue(250_000.7, 100_000, 20_000_000)).toBe(250_001);
    expect(validValue(1e15, 100_000, 20_000_000)).toBe(20_000_000);
  });
});

describe('Калькулятор: лимит на минимуме продукта', () => {
  it('банк даёт только минимум — сумма зафиксирована, ползунок не показываем', () => {
    expect(amountPinned(growth, decision({ outcome: 'MANUAL_REVIEW', limit: 1_000_000, offer: offer(1_000_000, 60) }))).toBe(true);
  });
  it('лимит выше минимума, отказ или расчёта нет — обычный ползунок', () => {
    expect(amountPinned(growth, decision({ limit: 5_000_000, offer: offer(5_000_000) }))).toBe(false);
    expect(amountPinned(growth, decision({ outcome: 'REJECTED', limit: 0 }))).toBe(false);
    expect(amountPinned(growth, undefined)).toBe(false);
  });
});
