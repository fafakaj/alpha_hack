import { describe, expect, it } from 'vitest';
import { OFFER_STATUS, TRIGGER_LABEL, applyUrl, share } from '../src/shared/domain/offers';

describe('J1: предложения', () => {
  it('«Оформить» подставляет условия и ID предложения', () => {
    const url = applyUrl({ id: 'x1', product: 'SECURED', amount: 5_000_000, termMonths: 84, collateral: true });
    expect(url.startsWith('/app/apply/secured?')).toBe(true);
    const q = new URLSearchParams(url.split('?')[1]);
    expect([q.get('offer'), q.get('amount'), q.get('term'), q.get('source'), q.get('collateral')]).toEqual(['x1', '5000000', '84', 'bank_offer', '1']);
  });
  it('доля не делит на ноль', () => expect([share(1, 4), share(0, 0)]).toEqual([0.25, null]));
  it('у каждого повода и статуса есть подпись', () => {
    expect(Object.values(TRIGGER_LABEL).every(Boolean)).toBe(true);
    expect(Object.values(OFFER_STATUS).every((s) => s.label && s.tone)).toBe(true);
  });
});
