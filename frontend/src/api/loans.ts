// Кредит после выдачи (J3): типы и вызовы. Отдельно от client.ts, чтобы общий файл не рос.
import { request } from './client';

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
}

export interface LoanOperationDto {
  no: number;
  businessDate: string;
  at: string;
  kind: 'DISBURSEMENT' | 'ACCRUAL' | 'PENALTY' | 'PAYMENT' | 'ADVANCE_APPLIED';
  amount: number;
  principal: number;
  interest: number;
  fee: number;
  penalty: number;
  actor: string;
}

export interface LoanDetailsDto {
  loan: LoanDto;
  schedule: Array<{ no: number; dueOn: string; total: number; principal: number; interest: number; fee: number; paid: number; state: PaymentState }>;
  operations: LoanOperationDto[];
  availableActions: Array<'PAY' | 'ADVANCE'>;
  maxPayment: number;
}

export interface BankLoanDto {
  details: LoanDetailsDto;
  companyInn: string;
  agentId?: string;
  /** Сверка остатков с операциями: пусто — сходится */
  discrepancies: string[];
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
  }>;
}

export const loansApi = {
  list: (inn: string) => request<LoanDto[]>('GET', `/companies/${inn}/loans`),
  get: (inn: string, id: string) => request<LoanDetailsDto>('GET', `/companies/${inn}/loans/${id}`),
  pay: (inn: string, id: string, amount: number, key: string) =>
    request<LoanDetailsDto>('POST', `/companies/${inn}/loans/${id}/payments`, { amount }, { 'Idempotency-Key': key }),
  portfolio: (delay: string | null) => request<PortfolioDto>('GET', `/backoffice/loans${delay ? `?delay=${delay}` : ''}`),
  bankLoan: (id: string) => request<BankLoanDto>('GET', `/backoffice/loans/${id}`),
  /** Имитация времени: ответ 202, дату двигает фоновый обработчик. Токен аналитика — как у методов бэк-офиса */
  advance: (id: string, step: { days?: number; months?: number }, behaviour: Behaviour) =>
    request<{ until: string }>('POST', `/demo/loans/${id}/advance`, { ...step, behaviour }),
};
