import type { useBankUser } from '../../shared/state/store';

/** Что BankLayout передаёт экранам бэк-офиса через Outlet: кто вошёл и с какими ролями */
export interface BankOutletContext {
  bank: ReturnType<typeof useBankUser>;
}
