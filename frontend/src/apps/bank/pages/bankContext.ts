import type { useBankUser } from '../state/store';

/** Что BankLayout передаёт экранам бэк-офиса через Outlet: кто вошёл и с какими ролями */
export interface BankOutletContext {
  bank: ReturnType<typeof useBankUser>;
}
