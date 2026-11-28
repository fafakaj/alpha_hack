// Пометка жюри J16: правила экранов. Номер бага — в имени теста, числа «до» — в docs/jury/J16.md
import { readFileSync, readdirSync } from 'node:fs';
import { join } from 'node:path';
import { describe, expect, it } from 'vitest';
import { amountPinned, applyChoices, counterOfferHint, draftFor, fastProbeAmount, gapCoverageText, limitZones, sliderStep, parseCreditValue } from '../src/shared/domain/calculator';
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
  it('контроферта сохраняет отдельные предложенные и запрошенные условия', () => {
    expect(applyChoices(decision({ outcome: 'COUNTER_OFFER', offer: offer(500_000) }), { amount: 600_000, termMonths: 12 })).toMatchObject([{ label: 'Оформить 500 тыс. ₽', amount: 500_000 }, { amount: 600_000, termMonths: 12 }]);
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

describe('Точность и границы ввода', () => {
  const amount = (v: number | string) => parseCreditValue(v, 100_000, 20_000_000, true);
  it('принимает копейки, пробелы и границы', () => {
    expect(['100 000,01', '250 000.70', 100_000, 20_000_000].map(amount)).toEqual([100000.01, 250000.7, 100000, 20000000]);
  });
  it('сохраняет незавершённый ввод вне расчёта', () => {
    for (const v of ['', '250000,', '10', '20000000.01', '1e6', '-200000', '250000.001', NaN, Infinity]) expect(amount(v)).toBeNull();
  });
  it('проверяет срок в целых месяцах', () => {
    expect(['', '11', '12', '13.5', '60', '61'].map(v => parseCreditValue(v, 12, 60))).toEqual([null, null, 12, null, 60, null]);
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

describe('Лимит быстрого решения: путь подачи виден и подписан по ответу движка', () => {
  const growthAuto = product({ id: 'growth', minAmount: 1_000_000, maxAmount: 30_000_000, minTerm: 12, maxTerm: 60, autoDecisionLimit: 10_000_000 });
  const asked = { amount: 12_000_000, termMonths: 24 };
  const manual = decision({ outcome: 'MANUAL_REVIEW', limit: 15_000_000, offer: offer(12_000_000, 24) });

  it('у каждого варианта свой путь: сам движок, аналитик или заявка на свою сумму', () => {
    expect(applyChoices(decision({ outcome: 'COUNTER_OFFER', offer: offer(500_000) }), { amount: 600_000, termMonths: 12 }).map((c) => c.route)).toEqual(['fast', 'bank']);
    expect(applyChoices(decision({ outcome: 'MANUAL_REVIEW', offer: offer(1_200_000) }), { amount: 5_000_000, termMonths: 12 }).map((c) => c.route)).toEqual(['review', 'review']);
    expect(applyChoices(decision({ offer: offer(500_000) }), { amount: 500_000, termMonths: 12 }).map((c) => c.route)).toEqual(['fast']);
  });

  it('сумма выше лимита автоматического решения — пересчитываем на лимите', () => {
    expect(fastProbeAmount(growthAuto, manual, asked)).toBe(10_000_000);
    // Сумма в пределах лимита, а решает аналитик (например, из-за текущих долгов) — меньшая сумма не поможет
    expect(fastProbeAmount(growthAuto, decision({ outcome: 'MANUAL_REVIEW', limit: 15_000_000, offer: offer(8_000_000, 24) }), { amount: 8_000_000, termMonths: 24 })).toBeNull();
    expect(fastProbeAmount(growthAuto, decision({ offer: offer(12_000_000, 24), limit: 15_000_000 }), asked)).toBeNull();
    expect(fastProbeAmount({ ...growthAuto, autoDecisionLimit: 0 }, manual, asked)).toBeNull();
  });

  it('движок одобрил сумму на лимите сам — первым идёт «оформить сразу», своя сумма остаётся у аналитика', () => {
    const fast = decision({ outcome: 'APPROVED', limit: 15_000_000, offer: offer(10_000_000, 24) });
    expect(applyChoices(manual, asked, fast).map((c) => [c.route, c.label, c.amount, c.primary])).toEqual([
      ['fast', 'Оформить 10 млн ₽ сразу', 10_000_000, true],
      ['review', 'Подать на 12 млн ₽ — решит аналитик', 12_000_000, false],
    ]);
    // На лимите тоже нужен аналитик — быстрого варианта нет, обещать его нельзя
    expect(applyChoices(manual, asked, decision({ outcome: 'MANUAL_REVIEW', offer: offer(10_000_000, 24) })).map((c) => c.route)).toEqual(['review']);
  });

  it('зоны шкалы: сразу — до лимита автоматического решения, с аналитиком — до лимита банка, выше — банк не даст', () => {
    expect(limitZones(growthAuto, decision({ offer: offer(5_000_000, 24), limit: 15_000_000 }))).toEqual({ min: 1_000_000, max: 30_000_000, fast: 10_000_000, limit: 15_000_000 });
    expect(limitZones(growthAuto, manual, decision({ outcome: 'APPROVED', offer: offer(10_000_000, 24) }))).toMatchObject({ fast: 10_000_000, limit: 15_000_000 });
    // Решает аналитик и быстрого варианта нет — зелёной зоны нет
    expect(limitZones(growthAuto, manual)).toMatchObject({ fast: 0, limit: 15_000_000 });
    expect(limitZones(growthAuto, decision({ outcome: 'REJECTED' }))).toBeNull();
    // Вся шкала — быстрое решение: объяснять нечего
    expect(limitZones({ ...growthAuto, autoDecisionLimit: 30_000_000 }, decision({ offer: offer(5_000_000, 24), limit: 30_000_000 }))).toBeNull();
  });
});

describe('Остаток лимита авторешения из API', () => {
  const p = product({ ...growth, autoDecisionLimit: 10_000_000 });
  const withAuto = (autoLimit: number) => decision({ outcome: 'MANUAL_REVIEW', limit: 15_000_000, offer: offer(12_000_000, 36), breakdown: { autoLimit } as Decision['breakdown'] });
  it('пересчитывает на свободные 6 млн, а не на общие 10 млн', () => {
    expect(fastProbeAmount(p, withAuto(6_000_000), { amount: 12_000_000, termMonths: 36 })).toBe(6_000_000);
    expect(limitZones(p, { ...withAuto(6_000_000), outcome: 'APPROVED' })?.fast).toBe(6_000_000);
  });
  it('не предлагает автоматическую выдачу при исчерпанном лимите', () => {
    expect(fastProbeAmount(p, withAuto(0), { amount: 12_000_000, termMonths: 36 })).toBeNull();
  });
});
