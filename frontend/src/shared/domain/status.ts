import type { AppStatus, LoanApplication } from './types';

/** Таблица допустимых переходов — та же, что в диаграмме состояний (docs/architecture.md §2.4) */
const TRANSITIONS: Record<AppStatus, AppStatus[]> = {
  // Черновик агента: в банк уходит только после подтверждения клиентом
  DRAFT: ['AWAITING_CLIENT', 'CANCELLED'],
  AWAITING_CLIENT: ['DRAFT', 'SUBMITTED', 'CANCELLED'],
  SUBMITTED: ['VALIDATION', 'CANCELLED'],
  VALIDATION: ['NEED_INFO', 'ENRICHMENT', 'CANCELLED'],
  NEED_INFO: ['VALIDATION', 'MANUAL_REVIEW', 'CANCELLED'],
  ENRICHMENT: ['SCORING', 'CANCELLED'],
  SCORING: ['APPROVED', 'COUNTER_OFFER', 'MANUAL_REVIEW', 'REJECTED'],
  MANUAL_REVIEW: ['APPROVED', 'COUNTER_OFFER', 'NEED_INFO', 'REJECTED', 'CANCELLED'],
  APPROVED: ['OFFER_ACCEPTED', 'CANCELLED'],
  COUNTER_OFFER: ['OFFER_ACCEPTED', 'CANCELLED'],
  OFFER_ACCEPTED: ['SIGNING', 'CANCELLED'],
  SIGNING: ['DISBURSED'],
  REJECTED: [],
  DISBURSED: [],
  CANCELLED: [],
};

export function canMove(from: AppStatus, to: AppStatus): boolean {
  return TRANSITIONS[from].includes(to);
}

export function isFinalStatus(status: AppStatus): boolean {
  return TRANSITIONS[status].length === 0;
}

export function assertCanMove(from: AppStatus, to: AppStatus): void {
  if (!canMove(from, to)) throw new Error(`Недопустимый переход ${from} → ${to}`);
}

export const STATUS_LABEL: Record<AppStatus, string> = {
  DRAFT: 'Черновик',
  AWAITING_CLIENT: 'Ждёт подтверждения',
  SUBMITTED: 'Отправлена',
  VALIDATION: 'Проверяем данные',
  NEED_INFO: 'Нужна информация',
  ENRICHMENT: 'Собираем сведения',
  SCORING: 'Считаем условия',
  MANUAL_REVIEW: 'У аналитика',
  APPROVED: 'Одобрено',
  COUNTER_OFFER: 'Другие условия',
  REJECTED: 'Отказ',
  OFFER_ACCEPTED: 'Условия приняты',
  SIGNING: 'Подписание',
  DISBURSED: 'Деньги на счёте',
  CANCELLED: 'Отменена',
};

export type StatusTone = 'green' | 'orange' | 'red' | 'blue' | 'grey';

export const STATUS_TONE: Record<AppStatus, StatusTone> = {
  DRAFT: 'grey',
  AWAITING_CLIENT: 'orange',
  SUBMITTED: 'blue',
  VALIDATION: 'blue',
  NEED_INFO: 'orange',
  ENRICHMENT: 'blue',
  SCORING: 'blue',
  MANUAL_REVIEW: 'blue',
  APPROVED: 'green',
  COUNTER_OFFER: 'orange',
  REJECTED: 'red',
  OFFER_ACCEPTED: 'green',
  SIGNING: 'blue',
  DISBURSED: 'green',
  CANCELLED: 'grey',
};

/** Этапы трекера для клиента: «как у доставки» */
export interface TrackerStage {
  key: string;
  title: string;
  hint: string;
  statuses: AppStatus[];
}

export const TRACKER_STAGES: TrackerStage[] = [
  { key: 'submit', title: 'Заявка отправлена', hint: 'Мы получили параметры и согласия', statuses: ['SUBMITTED'] },
  { key: 'check', title: 'Проверяем данные', hint: 'Полнота анкеты и документов', statuses: ['VALIDATION', 'NEED_INFO'] },
  { key: 'enrich', title: 'Собираем сведения', hint: 'Реестр, отчётность в ФНС, кредитная история, обороты', statuses: ['ENRICHMENT'] },
  { key: 'score', title: 'Считаем условия', hint: 'Оцениваем надёжность бизнеса и подбираем сумму, срок и ставку', statuses: ['SCORING', 'MANUAL_REVIEW'] },
  { key: 'decision', title: 'Решение', hint: 'Одобрение, другие условия или отказ с объяснением', statuses: ['APPROVED', 'COUNTER_OFFER', 'REJECTED'] },
  { key: 'sign', title: 'Подписание', hint: 'Подпись договора в кабинете', statuses: ['OFFER_ACCEPTED', 'SIGNING'] },
  { key: 'money', title: 'Деньги на счёте', hint: 'Зачисление и график платежей', statuses: ['DISBURSED'] },
];

/** Заявка агента, которую клиент ещё не подтвердил: в банк она не ушла */
export const NOT_SENT: AppStatus[] = ['DRAFT', 'AWAITING_CLIENT'];

export function stageIndex(status: AppStatus): number {
  if (NOT_SENT.includes(status) || status === 'CANCELLED') return -1;
  return TRACKER_STAGES.findIndex((s) => s.statuses.includes(status));
}

/** Этап заявки: документы, которые попросил аналитик, — на этапе аналитика, а не проверки анкеты */
export function stageOf(app: Pick<LoanApplication, 'status' | 'infoRequest'>): number {
  return stageIndex(app.status === 'NEED_INFO' && app.infoRequest?.byAnalyst ? 'MANUAL_REVIEW' : app.status);
}

export const IN_PROGRESS: AppStatus[] = ['SUBMITTED', 'VALIDATION', 'ENRICHMENT', 'SCORING', 'SIGNING'];
