import type { ClientOffer, OfferStatus, OfferTrigger } from '../api/offers';
import type { StatusTone } from './status';

export const TRIGGER_LABEL: Record<OfferTrigger, string> = {
  CASH_GAP: 'Кассовый разрыв',
  LOAN_HALF_REPAID: 'Кредит погашен наполовину',
  LOAN_CLOSED: 'Кредит закрыт',
  REVENUE_GROWTH: 'Выручка выросла',
  LIMIT_EXPIRING: 'Лимит заканчивается',
  REJECTION_LIFTED: 'Причина отказа снята',
  REGULAR: 'Обороты позволяют',
};

export const OFFER_STATUS: Record<OfferStatus, { label: string; tone: StatusTone }> = {
  NEW: { label: 'Новое', tone: 'blue' },
  SENT: { label: 'Отправлено', tone: 'orange' },
  VIEWED: { label: 'Просмотрено', tone: 'orange' },
  APPLIED: { label: 'Заявка', tone: 'green' },
  DISBURSED: { label: 'Выдано', tone: 'green' },
  DISMISSED: { label: 'Неинтересно', tone: 'grey' },
  DECLINED: { label: 'Не оформлено', tone: 'grey' },
  EXPIRED: { label: 'Срок прошёл', tone: 'grey' },
  RENEWAL_REQUESTED: { label: 'Клиент запросил продление', tone: 'grey' },
  WITHDRAWN: { label: 'Отозвано', tone: 'grey' },
};

export const DISMISS_REASONS = ['Не нужно сейчас', 'Дорого', 'Мала сумма', 'Есть предложение другого банка', 'Другое'];

/** «Оформить» открывает заявку с условиями предложения; сервер ещё раз проверит владельца, срок и продукт */
export function applyUrl(o: Pick<ClientOffer, 'id' | 'product' | 'amount' | 'termMonths' | 'collateral' | 'collateralType' | 'collateralValue'>): string {
  const params = new URLSearchParams({ amount: String(o.amount), term: String(o.termMonths), offer: o.id, source: 'bank_offer', ...(o.collateral ? { collateral: '1' } : {}) });
  if (o.collateral && o.collateralType && o.collateralValue) {
    params.set('ctype', o.collateralType);
    params.set('cvalue', String(o.collateralValue));
  }
  return `/app/apply/${o.product.toLowerCase()}?${params}`;
}

export const formatUntil = (iso: string) => new Date(iso).toLocaleDateString('ru-RU', { day: 'numeric', month: 'long', timeZone: 'Europe/Moscow' });

/** Доля шага воронки; null — делить не на что */
export const share = (part: number, whole: number): number | null => (whole === 0 ? null : part / whole);
