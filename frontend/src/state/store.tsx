// Состояние кабинета. Источник правды — API бэкенда: заявки, решения, статусы конвейера, профиль компании.
// Локально храним только сессию вкладки: какая компания вошла (токен клиента с ИНН — в api/client).
import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import {
  api,
  ApiError,
  BANK_AUTH_EVENT,
  CLIENT_AUTH_EVENT,
  hasBankToken,
  hasClientToken,
  setBankToken,
  setClientToken,
  type DemoCompany,
  type SubmitInput,
  type UnderwriterTerms,
  type Verdict,
} from '../api/client';
import type { LoanApplication } from '../domain/types';

export interface Session {
  inn: string;
  userName: string;
  companyName: string;
  role: string;
}

const SESSION_KEY = 'alfa-vovremya-session';
const IN_FLIGHT = new Set(['SUBMITTED', 'VALIDATION', 'ENRICHMENT', 'SCORING', 'SIGNING']);

interface Store {
  session: Session | null;
  /** Вход клиента по ИНН: токен с ИНН компании (демо Альфа ID) */
  login(inn: string, role?: string, userName?: string): Promise<Session>;
  logout(): void;
  switchCompany(inn: string): Promise<void>;
  demoCompanies: DemoCompany[];

  /** Кабинет: заявки своей компании. Бэк-офис: очередь всех заявок */
  applications: LoanApplication[];
  setBankView(on: boolean): void;
  online: boolean | null;
  error: string | null;
  clearError(): void;
  refresh(): Promise<void>;

  bkiDown: boolean;
  setBkiDown(down: boolean): Promise<void>;
  aiModel: string | null;

  submit(input: SubmitInput): Promise<string>;
  uploadStatement(id: string, file: File): Promise<void>;
  acceptOffer(id: string): Promise<void>;
  sign(id: string, offerDigest: string): Promise<void>;
  cancel(id: string): Promise<void>;
  underwriterDecide(id: string, outcome: Verdict, comment: string, terms?: UnderwriterTerms): Promise<void>;
  restartPipeline(id: string): Promise<void>;
  reset(): Promise<void>;
}

const StoreContext = createContext<Store | null>(null);

function loadSession(): Session | null {
  try {
    const raw = sessionStorage.getItem(SESSION_KEY);
    return raw && hasClientToken() ? (JSON.parse(raw) as Session) : null;
  } catch {
    return null;
  }
}

function saveSession(session: Session | null) {
  try {
    if (session) sessionStorage.setItem(SESSION_KEY, JSON.stringify(session));
    else sessionStorage.removeItem(SESSION_KEY);
  } catch {
    // приватный режим — сессия живёт до перезагрузки
  }
}

export function StoreProvider({ children }: { children: ReactNode }) {
  const [session, setSession] = useState<Session | null>(loadSession);
  const [applications, setApplications] = useState<LoanApplication[]>([]);
  const [online, setOnline] = useState<boolean | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [bkiDown, setBkiDownState] = useState(false);
  const [aiModel, setAiModel] = useState<string | null>(null);
  const [bankView, setBankView] = useState(false);
  const [demoCompanies, setDemoCompanies] = useState<DemoCompany[]>([]);
  const appsRef = useRef(applications);
  appsRef.current = applications;
  const scopeRef = useRef({ bankView, inn: session?.inn ?? null });
  scopeRef.current = { bankView, inn: session?.inn ?? null };

  // Токен клиента истёк — сессия закончилась, кабинет попросит войти снова
  useEffect(() => {
    const onExpired = () => {
      saveSession(null);
      setSession(null);
    };
    window.addEventListener(CLIENT_AUTH_EVENT, onExpired);
    return () => window.removeEventListener(CLIENT_AUTH_EVENT, onExpired);
  }, []);

  useEffect(() => {
    api
      .demoCompanies()
      .then(setDemoCompanies)
      .catch(() => setDemoCompanies([]));
  }, []);

  const refresh = useCallback(async () => {
    try {
      const scope = scopeRef.current;
      if (scope.bankView) setApplications(hasBankToken() ? await api.queue() : []);
      else if (scope.inn && hasClientToken()) setApplications(await api.companyApplications(scope.inn));
      else setApplications([]);
      setOnline(true);
    } catch (e) {
      setOnline(e instanceof ApiError && e.status !== 0 ? true : false);
      if (!(e instanceof ApiError) || (e.status !== 0 && e.status !== 401)) setError((e as Error).message);
    }
  }, []);

  // Смена компании или раздела — сразу перечитываем список
  useEffect(() => {
    setApplications([]);
    void refresh();
  }, [bankView, session?.inn, refresh]);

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

  useEffect(() => {
    api
      .aiStatus()
      .then((s) => setAiModel(s.llmAvailable ? (s.model ?? 'LLM') : null))
      .catch(() => setAiModel(null));
  }, [online]);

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

  const login = useCallback(async (inn: string, role?: string, userName?: string) => {
    const me = await api.clientLogin(inn);
    const next: Session = { inn: me.inn, userName: userName?.trim() || me.name, companyName: me.companyName, role: role ?? 'Владелец' };
    saveSession(next);
    setSession(next);
    return next;
  }, []);

  const store = useMemo<Store>(() => {
    const inn = session?.inn ?? '';
    return {
      session,
      login,
      logout: () => {
        setClientToken(null);
        saveSession(null);
        setSession(null);
      },
      switchCompany: async (nextInn) => {
        try {
          await login(nextInn);
        } catch (e) {
          setError((e as Error).message);
        }
      },
      demoCompanies,
      applications,
      setBankView,
      online,
      error,
      clearError: () => setError(null),
      refresh,
      bkiDown,
      setBkiDown: async (down) => {
        await run(() => api.setFault('bki', down));
        setBkiDownState(down);
      },
      aiModel,
      submit: async (input) => {
        let id = '';
        await run(async () => {
          id = (await api.submit(inn, input, crypto.randomUUID())).id;
        });
        return id;
      },
      uploadStatement: (id, file) => run(() => api.uploadStatement(inn, id, file)),
      acceptOffer: (id) => run(() => api.acceptOffer(inn, id)),
      sign: (id, digest) => run(() => api.sign(inn, id, digest)),
      cancel: (id) => run(() => api.cancel(inn, id)),
      underwriterDecide: (id, outcome, comment, terms) => run(() => api.decide(id, outcome, comment, terms)),
      restartPipeline: (id) => run(() => api.restart(id)),
      reset: () => run(() => api.reset()),
    };
  }, [session, login, demoCompanies, applications, online, error, refresh, bkiDown, aiModel, run]);

  return <StoreContext.Provider value={store}>{children}</StoreContext.Provider>;
}

export function useStore(): Store {
  const store = useContext(StoreContext);
  if (!store) throw new Error('useStore outside StoreProvider');
  return store;
}

/** Аналитик бэк-офиса: имя из токена (GET /backoffice/me), вход и выход */
export function useBankUser() {
  const [name, setName] = useState<string | null>(null);
  const [checked, setChecked] = useState(!hasBankToken());
  useEffect(() => {
    const load = () => {
      if (!hasBankToken()) {
        setName(null);
        setChecked(true);
        return;
      }
      api
        .bankMe()
        .then((me) => setName(me.name))
        .catch(() => setName(null))
        .finally(() => setChecked(true));
    };
    load();
    window.addEventListener(BANK_AUTH_EVENT, load);
    return () => window.removeEventListener(BANK_AUTH_EVENT, load);
  }, []);
  return {
    name,
    checked,
    login: (login: string, password: string) => api.bankLogin(login, password),
    logout: () => setBankToken(null),
  };
}
