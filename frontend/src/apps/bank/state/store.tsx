// Состояние бэк-офиса. Источник правды — API: очередь заявок аналитика. Кабинета клиента здесь нет.
import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { api, BANK_AUTH_EVENT, hasBankToken, setBankToken, type Verdict } from '../api';
import { ApiError } from '../../../shared/api/http';
import type { UnderwriterTerms } from '../../../shared/api/dto';
import type { LoanApplication } from '../../../shared/domain/types';

const IN_FLIGHT = new Set(['SUBMITTED', 'VALIDATION', 'ENRICHMENT', 'SCORING', 'SIGNING']);

interface Store {
  applications: LoanApplication[];
  online: boolean | null;
  error: string | null;
  clearError(): void;
  refresh(): Promise<void>;
  bkiDown: boolean;
  setBkiDown(down: boolean): Promise<void>;
  underwriterDecide(id: string, outcome: Verdict, comment: string, terms?: UnderwriterTerms): Promise<void>;
  returnForRework(id: string, comment: string): Promise<void>;
  retryPipeline(id: string): Promise<void>;
  reset(): Promise<void>;
}

const StoreContext = createContext<Store | null>(null);

/** Очередь видит только аналитик: маркетингу её не запрашиваем (иначе 403 в консоли). Роль узнаём один раз до смены входа */
let queueAllowed: Promise<boolean> | null = null;
window.addEventListener(BANK_AUTH_EVENT, () => (queueAllowed = null));

async function bankQueue(): Promise<LoanApplication[]> {
  queueAllowed ??= api.bankMe().then(
    (me) => (me.roles ?? [me.role]).includes('underwriter'),
    (e: unknown) => {
      queueAllowed = null;
      throw e;
    },
  );
  return (await queueAllowed) ? api.queue() : [];
}

export function StoreProvider({ children }: { children: ReactNode }) {
  const [applications, setApplications] = useState<LoanApplication[]>([]);
  const [online, setOnline] = useState<boolean | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [bkiDown, setBkiDownState] = useState(false);
  const appsRef = useRef(applications);
  appsRef.current = applications;

  const refresh = useCallback(async () => {
    try {
      setApplications(hasBankToken() ? await bankQueue() : []);
      setOnline(true);
    } catch (e) {
      setOnline(false);
      if (!(e instanceof ApiError) || e.status !== 0) setError((e as Error).message);
    }
  }, []);

  // Опрос: часто, пока заявки едут по конвейеру; редко в покое
  useEffect(() => {
    let timer: number;
    const tick = async () => {
      await refresh();
      const busy = appsRef.current.some((a) => IN_FLIGHT.has(a.status));
      timer = window.setTimeout(tick, busy ? 1000 : 4000);
    };
    void tick();
    return () => window.clearTimeout(timer);
  }, [refresh]);

  const run = useCallback(
    async (action: () => Promise<unknown>) => {
      try {
        await action();
        await refresh();
      } catch (e) {
        setError((e as Error).message);
        throw e;
      }
    },
    [refresh],
  );

  const store = useMemo<Store>(
    () => ({
      applications,
      online,
      error,
      clearError: () => setError(null),
      refresh,
      bkiDown,
      setBkiDown: async (down) => {
        await run(() => api.setFault('bki', down));
        setBkiDownState(down);
      },
      underwriterDecide: (id, outcome, comment, terms) => run(() => api.decide(id, outcome, comment, terms)),
      returnForRework: (id, comment) => run(() => api.returnForRework(id, comment)),
      retryPipeline: (id) => run(() => api.retryPipeline(id)),
      reset: () => run(() => api.reset()),
    }),
    [applications, online, error, refresh, bkiDown, run],
  );

  return <StoreContext.Provider value={store}>{children}</StoreContext.Provider>;
}

export function useStore(): Store {
  const store = useContext(StoreContext);
  if (!store) throw new Error('useStore outside StoreProvider');
  return store;
}

/** Сотрудник бэк-офиса: имя и роли из токена (GET /backoffice/me), вход и выход */
export function useBankUser() {
  const [name, setName] = useState<string | null>(null);
  const [roles, setRoles] = useState<string[]>([]);
  const [checked, setChecked] = useState(!hasBankToken());
  useEffect(() => {
    const load = () => {
      if (!hasBankToken()) {
        setName(null);
        setRoles([]);
        setChecked(true);
        return;
      }
      api
        .bankMe()
        .then((me) => {
          setName(me.name);
          setRoles(me.roles ?? [me.role]);
        })
        .catch(() => setName(null))
        .finally(() => setChecked(true));
    };
    load();
    window.addEventListener(BANK_AUTH_EVENT, load);
    return () => window.removeEventListener(BANK_AUTH_EVENT, load);
  }, []);
  return {
    name,
    roles,
    /** Решения по заявкам — только аналитик; лента — маркетинг */
    isUnderwriter: roles.includes('underwriter'),
    isMarketing: roles.includes('marketing'),
    isManager: roles.includes('manager'),
    checked,
    login: (login: string, password: string) => api.bankLogin(login, password),
    logout: () => setBankToken(null),
  };
}

