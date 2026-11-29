import type { LoanDetailsDto } from '../src/shared/api/loans';

export const details: LoanDetailsDto = {
  loan: {
    id: 'loan-1', number: 'К-1', applicationId: 'application-1', product: 'OVERDRAFT', productName: 'Овердрафт',
    revolving: true, status: 'ACTIVE', approvedAmount: 100_000, rate: 0.18, termMonths: 12, overdraftInterestPerDay: 9.86,
    openedOn: '2026-01-01', businessDate: '2026-04-01', principalOutstanding: 20_000, principalDisbursed: 20_000,
    dueNow: 0, overdueAmount: 0, penaltyDue: 0, advanceBalance: 0, daysPastDue: 0, paymentsTotal: 12,
    paymentsPaid: 3, nextStep: { title: 'Платёж', text: 'Внесите платёж', amount: 500 }, availableLimit: 80_000,
    overdraftDebt: 20_000, undrawnAmount: 0, signals: [],
  },
  availableActions: [{ code: 'DRAW', allowed: true }, { code: 'RESTRUCTURE', allowed: true }, { code: 'EARLY_REPAY', allowed: true }],
  maxExtendMonths: 12, maxPayment: 20_000, operations: [], schedule: [], restructurings: [], tranches: [],
};
