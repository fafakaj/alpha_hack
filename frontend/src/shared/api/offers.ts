// Предложения банка (J1): кабинет клиента и рабочее место менеджера
import { request } from './client';

export type OfferTrigger = 'CASH_GAP' | 'LOAN_HALF_REPAID' | 'LOAN_CLOSED' | 'REVENUE_GROWTH' | 'LIMIT_EXPIRING' | 'REJECTION_LIFTED' | 'REGULAR';
export type OfferStatus = 'NEW' | 'SENT' | 'VIEWED' | 'APPLIED' | 'DISBURSED' | 'DISMISSED' | 'DECLINED' | 'EXPIRED' | 'WITHDRAWN' | 'RENEWAL_REQUESTED';

export interface ClientOffer {
  renewalLoanId?: string;
  id: string;
  product: string;
  productName: string;
  amount: number;
  termMonths: number;
  rate: number;
  monthlyPayment: number;
  collateral: boolean;
  collateralType?: string | null;
  collateralValue?: number | null;
  why: string;
  reasons: string[];
  needsAnalyst: boolean;
  withBureau: boolean;
  validUntil: string;
  status: OfferStatus;
}

export interface ManagerOffer extends Omit<ClientOffer, 'collateral'> {
  companyInn: string;
  companyName?: string;
  industry?: string;
  trigger: OfferTrigger;
  priority: number;
  priorityParts: { chance: number; value: number; urgency: number; total: number };
  control: boolean;
  createdAt: string;
  postponedUntil?: string;
  channel?: 'CLIENT' | 'AGENT' | 'CAMPAIGN';
  agentId?: string;
  sentBy?: string;
  sentAt?: string;
  viewedAt?: string;
  dismissReason?: string;
  applicationId?: string;
}

export interface OfferCard {
  offer: ManagerOffer;
  arguments: string[];
  objections: Array<{ objection: string; answer: string }>;
  history: ManagerOffer[];
  agents: Array<{ agentId: string; name: string; organization: string }>;
  result?: { status: string; amount?: number; rate?: number; explanation?: string };
}

export interface Campaign {
  id: string;
  name: string;
  product?: string;
  trigger?: OfferTrigger;
  minPriority: number;
  status: 'DRAFT' | 'RUNNING' | 'STOPPED';
  createdBy: string;
  sent: number;
}

export interface FunnelRow {
  key: string;
  calculated: number;
  sent: number;
  viewed: number;
  applied: number;
  approved: number;
  disbursed: number;
  disbursedAmount: number;
  medianDaysToApply?: number | null;
  dismissed: number;
}

export interface OfferMetrics {
  total: FunnelRow;
  byChannel: FunnelRow[];
  byTrigger: FunnelRow[];
  byProduct: FunnelRow[];
  dismissReasons: Array<{ reason: string; count: number }>;
  shownCompanies: number;
  controlCompanies: number;
  shownRate?: number;
  controlRate?: number;
  effect?: number;
  effectNote: string;
  medianDaysToApply?: number;
  loansFromOffers: number;
  loansFromOffersOverdue: number;
}

const bank = '/backoffice/offers';
export const offersApi = {
  list: (inn: string) => request<ClientOffer[]>('GET', `/companies/${inn}/offers`),
  view: (inn: string, id: string) => request<ClientOffer>('POST', `/companies/${inn}/offers/${id}/view`),
  dismiss: (inn: string, id: string, reason: string) => request<ClientOffer>('POST', `/companies/${inn}/offers/${id}/dismiss`, { reason }),
  preferences: (inn: string) => request<{ enabled: boolean; softBureau: boolean }>('GET', `/companies/${inn}/offer-preferences`),
  setPreferences: (inn: string, p: { enabled: boolean; softBureau: boolean }) => request<{ enabled: boolean; softBureau: boolean }>('PUT', `/companies/${inn}/offer-preferences`, p),
  all: () => request<ManagerOffer[]>('GET', bank),
  card: (id: string) => request<OfferCard>('GET', `${bank}/${id}`),
  metrics: () => request<OfferMetrics>('GET', `${bank}/metrics`),
  scan: (inn?: string) => request<Array<{ inn: string; created: number; skipped: Array<{ product?: string; reason: string }> }>>('POST', `${bank}/scan`, { inn: inn ?? null }),
  send: (id: string) => request<ManagerOffer>('POST', `${bank}/${id}/send`),
  withdraw: (id: string) => request<ManagerOffer>('POST', `${bank}/${id}/withdraw`),
  assign: (id: string, agentId: string) => request<ManagerOffer>('POST', `${bank}/${id}/assign`, { agentId }),
  postpone: (id: string, days: number) => request<ManagerOffer>('POST', `${bank}/${id}/postpone`, { days }),
  campaigns: () => request<Campaign[]>('GET', '/backoffice/campaigns'),
  createCampaign: (c: { name: string; product?: string; trigger?: string; minPriority: number }) => request<Campaign>('POST', '/backoffice/campaigns', c),
  previewCampaign: (id: string) => request<{ companies: number; offers: number; excludedByFrequency: number; excludedByControl: number }>('GET', `/backoffice/campaigns/${id}/preview`),
  launchCampaign: (id: string) => request<Campaign>('POST', `/backoffice/campaigns/${id}/launch`),
  stopCampaign: (id: string) => request<Campaign>('POST', `/backoffice/campaigns/${id}/stop`),
};
