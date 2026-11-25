// Кредит после выдачи (J3): типы и вызовы. Отдельно от client.ts, чтобы общий файл не рос.
import { request, requestBlob } from './http';

export type LoanStatus = 'ACTIVE' | 'OVERDUE' | 'RESTRUCTURED' | 'DEFAULT' | 'CLOSED';
export type PaymentState = 'PLANNED' | 'DUE' | 'OVERDUE' | 'PAID';
export type Behaviour = 'PAY' | 'MISS' | 'PARTIAL';

export interface LoanNextStep {
  title: string;
  text: string;
  amount?: number;
  on?: string;
}

export interface LoanDto {
  id: string;
  number: string;
  applicationId: string;
  product: string;
  productName: string;
  /** Овердрафт: график — плата за лимит, основного долга в нём нет */
  revolving: boolean;
  status: LoanStatus;
  approvedAmount: number;
  rate: number;
  termMonths: number;
  openedOn: string;
  /** Дата, по которую кредит обработан. На демо её двигает имитация */
  businessDate: string;
  closedOn?: string;
  principalOutstanding: number;
  dueNow: number;
  overdueAmount: number;
  penaltyDue: number;
  advanceBalance: number;
  daysPastDue: number;
  paymentsTotal: number;
  paymentsPaid: number;
  nextStep: LoanNextStep;
  availableLimit: number;
  overdraftDebt: number;
  undrawnAmount: number;
  signals: SignalDto[];
}

export interface SignalDto {
  code: string;
  level: 'YELLOW' | 'RED';
  message: string;
  advice: string;
  raisedOn: string;
  raisedAt: string;
  resolvedAt?: string;
}

/** Действие с причиной (F3): недоступное сейчас — с текстом, чужое роли — не приходит вовсе */
export interface AvailableAction {
  code: 'PAY' | 'EARLY_REPAY' | 'RESTRUCTURE' | 'DRAW' | 'REQUEST_TRANCHE' | 'DECIDE_RESTRUCTURING' | 'DECIDE_TRANCHE' | 'REVERSE' | 'ADVANCE' | 'CHANGE_PLAN' | 'SIGN_PLAN' | 'DECIDE_PLAN_CHANGE';
  allowed: boolean;
  reasonCode?: string;
  reason?: string;
}

export interface EarlyQuote {
  full: boolean;
  mode: EarlyMode;
  total: number;
  interest: number;
  principal: number;
  fromAdvance: number;
  saving: number;
  oldPayment: number;
  newPayment: number;
  oldLastPayment: string;
  newLastPayment: string;
  paymentsLeft: number;
}
export type EarlyMode = 'SHORTER_TERM' | 'SMALLER_PAYMENT';

export interface RestructuringPreview {
  principal: number;
  paymentsLeft: number;
  oldPayment: number;
  gracePayment: number;
  newPayment: number;
  oldLastPayment: string;
  newLastPayment: string;
}

export interface RestructuringDto {
  id: string;
  reason: string;
  graceMonths: number;
  extendMonths: number;
  status: 'REQUESTED' | 'AWAITING_SECOND' | 'APPROVED' | 'DECLINED' | 'CANCELLED';
  requestedAt: string;
  comment?: string;
  appliedOn?: string;
  preview?: RestructuringPreview;
  firstSignedBy?: string;
  decidedBy?: string;
  dscr?: number;
}

export type TrancheStatus = 'PLANNED' | 'REQUESTED' | 'NEED_INFO' | 'APPROVED' | 'DISBURSED' | 'DECLINED' | 'CANCELLED' | 'EXPIRED';
export interface TrancheDto {
  no: number;
  amount: number;
  plannedOn: string;
  purpose: string;
  document: string;
  status: TrancheStatus;
  disbursedOn?: string;
  comment?: string;
  documents: Array<{ id: string; trancheNo: number; kind: 'BASIS' | 'USAGE_PROOF'; fileName: string }>;
  firstSignedBy?: string;
  decidedBy?: string;
}
export interface TrancheCheck {
  code: string;
  passed: boolean;
  text: string;
}

export interface PlannedTranche {
  no: number;
  amount: number;
  month: number;
  purpose: string;
  document: string;
}
export interface TrancheAdvice {
  advice: 'PARTS' | 'SINGLE' | 'EITHER';
  plan: PlannedTranche[];
  isExample: boolean;
  interestSingle: number;
  interestParts: number;
  undrawnFee: number;
  benefit: number;
  reasons: string[];
}
export interface TrancheAdviceRecord {
  advice: TrancheAdvice['advice'];
  benefit: number;
  choice: 'APPLIED' | 'CHANGED' | 'DECLINED';
  reason?: string;
}

export interface LoanOperationDto {
  no: number;
  businessDate: string;
  at: string;
  id: string;
  kind: 'DISBURSEMENT' | 'ACCRUAL' | 'PENALTY' | 'PAYMENT' | 'ADVANCE_APPLIED' | 'EARLY_REPAYMENT' | 'DRAW' | 'REVERSAL';
  reversalOf?: string;
  note?: string;
  canReverse: boolean;
  amount: number;
  principal: number;
  interest: number;
  fee: number;
  penalty: number;
  actor: string;
}

export interface PlanChangeLine {
  no: number;
  amount: number;
  plannedOn: string;
  purpose: string;
  document: string;
}

/** Изменение плана после подписания: запрос клиента → согласие аналитика → новая подпись клиента */
export interface PlanChangeDto {
  id: string;
  reason: string;
  lines: PlanChangeLine[];
  fingerprint: string;
  status: 'REQUESTED' | 'AWAITING_SIGNATURE' | 'SIGNED' | 'DECLINED' | 'CANCELLED';
  requestedAt: string;
  comment?: string;
  signedAt?: string;
  decidedBy?: string;
}

export interface LoanDetailsDto {
  planChanges: PlanChangeDto[];
  loan: LoanDto;
  schedule: Array<{ no: number; dueOn: string; total: number; principal: number; interest: number; fee: number; paid: number; state: PaymentState }>;
  operations: LoanOperationDto[];
  availableActions: AvailableAction[];
  maxPayment: number;
  restructurings: RestructuringDto[];
  tranches: TrancheDto[];
  maxExtendMonths: number;
  drawdownEnd?: string;
}

export interface BankLoanDto {
  details: LoanDetailsDto;
  companyInn: string;
  agentId?: string;
  /** Сверка остатков с операциями: пусто — сходится */
  discrepancies: string[];
  signalHistory: SignalDto[];
  /** DSCR при новом графике по свежим данным */
  restructuringDscr?: number;
  trancheChecks?: TrancheCheck[];
}

export interface PortfolioDto {
  open: number;
  closed: number;
  principal: number;
  overdraftLimits: number;
  overduePrincipal: number;
  overdueShare?: number;
  defaults: number;
  buckets: Array<{ delay: string; days: string; count: number; principal: number; share?: number }>;
  loans: Array<{
    id: string;
    number: string;
    companyInn: string;
    productName: string;
    status: LoanStatus;
    openedOn: string;
    businessDate: string;
    approvedAmount: number;
    principalOutstanding: number;
    penaltyDue: number;
    daysPastDue: number;
    discrepancy?: string;
    signals: string[];
  }>;
  migrations: Array<{ from: string; to: string; count: number; worse: boolean }>;
  requests: Array<{ loanId: string; number: string; companyInn: string; what: string; at: string; text: string }>;
}

const loanPath = (inn: string, id: string) => `/companies/${inn}/loans/${id}`;

export const loansApi = {
  list: (inn: string) => request<LoanDto[]>('GET', `/companies/${inn}/loans`),
  get: (inn: string, id: string) => request<LoanDetailsDto>('GET', `/companies/${inn}/loans/${id}`),
  pay: (inn: string, id: string, amount: number, key: string) =>
    request<LoanDetailsDto>('POST', `/companies/${inn}/loans/${id}/payments`, { amount }, { 'Idempotency-Key': key }),
  quoteEarly: (inn: string, id: string, amount: number | null, mode: EarlyMode) => request<EarlyQuote>('POST', `${loanPath(inn, id)}/early-repayment/quote`, { amount, mode }),
  repayEarly: (inn: string, id: string, amount: number | null, mode: EarlyMode, expectedTotal: number, key: string) =>
    request<LoanDetailsDto>('POST', `${loanPath(inn, id)}/early-repayment`, { amount, mode, expectedTotal }, { 'Idempotency-Key': key }),
  draw: (inn: string, id: string, amount: number, key: string) => request<LoanDetailsDto>('POST', `${loanPath(inn, id)}/draws`, { amount }, { 'Idempotency-Key': key }),
  previewRestructuring: (inn: string, id: string, graceMonths: number, extendMonths: number) =>
    request<RestructuringPreview>('POST', `${loanPath(inn, id)}/restructurings/preview`, { graceMonths, extendMonths, reason: null }),
  requestRestructuring: (inn: string, id: string, graceMonths: number, extendMonths: number, reason: string) =>
    request<LoanDetailsDto>('POST', `${loanPath(inn, id)}/restructurings`, { graceMonths, extendMonths, reason }),
  cancelRestructuring: (inn: string, id: string, rid: string) => request<LoanDetailsDto>('POST', `${loanPath(inn, id)}/restructurings/${rid}/cancel`),
  trancheChecks: (inn: string, id: string, no: number) => request<TrancheCheck[]>('GET', `${loanPath(inn, id)}/tranches/${no}/checks`),
  requestTranche: (inn: string, id: string, no: number) => request<LoanDetailsDto>('POST', `${loanPath(inn, id)}/tranches/${no}/request`),
  cancelTranche: (inn: string, id: string, no: number) => request<LoanDetailsDto>('POST', `${loanPath(inn, id)}/tranches/${no}/cancel`),
  requestPlanChange: (inn: string, id: string, lines: PlanChangeLine[], reason: string) => request<LoanDetailsDto>('POST', `${loanPath(inn, id)}/plan-changes`, { lines, reason }),
  cancelPlanChange: (inn: string, id: string, rid: string) => request<LoanDetailsDto>('POST', `${loanPath(inn, id)}/plan-changes/${rid}/cancel`),
  signPlanChange: (inn: string, id: string, rid: string, fingerprint: string) => request<LoanDetailsDto>('POST', `${loanPath(inn, id)}/plan-changes/${rid}/sign`, { fingerprint }),
  uploadTrancheDocument: (inn: string, id: string, no: number, kind: 'BASIS' | 'USAGE_PROOF', file: File) => {
    const form = new FormData();
    form.append('file', file);
    form.append('kind', kind);
    return request<LoanDetailsDto>('POST', `${loanPath(inn, id)}/tranches/${no}/documents`, form);
  },
  /** Совет «частями или одной суммой»; undefined — продукт только одной суммой */
  trancheAdvice: (inn: string, body: { product: string; amount: number; termMonths: number; purpose: string; rate?: number; plan?: PlannedTranche[]; needAllNow?: boolean }) =>
    request<TrancheAdvice | undefined>('POST', `/companies/${inn}/tranche-advice`, body),
  exportClient: (inn: string, id: string, kind: 'schedule' | 'operations') => requestBlob(`${loanPath(inn, id)}/export?kind=${kind}`),
};

/** Методы бэк-офиса: токен сотрудника, в кабинет клиента не собираются */
export const bankLoansApi = {
  exportBank: (id: string, kind: 'schedule' | 'operations') => requestBlob(`/backoffice/loans/${id}/export?kind=${kind}`),
  decideRestructuring: (id: string, rid: string, approve: boolean, comment: string) => request<BankLoanDto>('POST', `/backoffice/loans/${id}/restructurings/${rid}/decision`, { approve, comment }),
  decideTranche: (id: string, no: number, verdict: 'APPROVE' | 'REQUEST_INFO' | 'DECLINE', comment: string) => request<BankLoanDto>('POST', `/backoffice/loans/${id}/tranches/${no}/decision`, { verdict, comment }),
  decidePlanChange: (id: string, rid: string, approve: boolean, comment: string) => request<BankLoanDto>('POST', `/backoffice/loans/${id}/plan-changes/${rid}/decision`, { approve, comment }),
  reverse: (id: string, operationId: string, reason: string) => request<BankLoanDto>('POST', `/backoffice/loans/${id}/operations/${operationId}/reversal`, { reason }),
  trancheDocument: (id: string, documentId: string) => requestBlob(`/backoffice/loans/${id}/documents/${documentId}`),
  /** Демо: поступления компании — доля от обычных; 1 — вернуть */
  setIncome: (inn: string, factor: number, spent = 0) => request<{ loansChecked: number }>('POST', '/demo/income', { inn, factor, spent }),
  portfolio: (delay: string | null, signal: string | null = null) => {
    const query = new URLSearchParams({ ...(delay ? { delay } : {}), ...(signal ? { signal } : {}) }).toString();
    return request<PortfolioDto>('GET', `/backoffice/loans${query ? `?${query}` : ''}`);
  },
  bankLoan: (id: string) => request<BankLoanDto>('GET', `/backoffice/loans/${id}`),
  /** Имитация времени: ответ 202, дату двигает фоновый обработчик. Токен аналитика — как у методов бэк-офиса */
  advance: (id: string, step: { days?: number; months?: number }, behaviour: Behaviour) =>
    request<{ until: string }>('POST', `/demo/loans/${id}/advance`, { ...step, behaviour }),
};
