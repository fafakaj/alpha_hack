import { requestId } from '../api/requestId';
// Состояние кабинета. Источник правды — API бэкенда: заявки, решения, статусы конвейера.
// Локально храним «сессию» (какая компания зашла); токен кабинета компании — в api/client.ts.
import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { api, ApiError, clearClientSession, BANK_AUTH_EVENT, CLIENT_AUTH_EVENT, hasBankToken, setActor, setBankToken, startClientSession, type SubmitInput, type UnderwriterTerms, type Verdict } from '../api/client';
import { PERSONAS, personaById } from '../domain/personas';
import type { LoanApplication, Persona } from '../domain/types';

export interface Session {
  personaId: string;
  registeredPersona?: Persona;
  userName: string;
  role: string;
}

const SESSION_KEY = 'alfa-vovremya-session';
/** Первый вход после онбординга: главная кабинета встречает клиента Альфакотом */
export const WELCOME_KEY = 'alfa-vovremya-welcome';
const IN_FLIGHT = new Set(['SUBMITTED', 'VALIDATION', 'ENRICHMENT', 'SCORING', 'SIGNING']);

interface Store {
  session: Session | null;
  /** Персона текущей сессии (для бэк-офиса без сессии — первая) */
  personaId: string;
  persona: Persona;
  login(session: Session): void;
  logout(): void;
  switchCompany(personaId: string): void;

  /** Кабинет: заявки своей компании. Бэк-офис: очередь всех заявок */
  applications: LoanApplication[];
  online: boolean | null;
  error: string | null;
  clearError(): void;
  refresh(): Promise<void>;

  bkiDown: boolean;
  setBkiDown(down: boolean): Promise<void>;
  aiModel: string | null;

  submit(input: SubmitInput): Promise<string>;
  uploadStatement(id: string, file: File): Promise<void>;
  uploadDocument(id: string, file: File): Promise<void>;
  acceptOffer(id: string): Promise<void>;
  sign(id: string): Promise<void>;
  cancel(id: string): Promise<void>;
  underwriterDecide(id: string, outcome: Verdict, comment: string, terms?: UnderwriterTerms): Promise<void>;
  returnForRework(id: string, comment: string): Promise<void>;
  retryPipeline(id: string): Promise<void>;
  reset(): Promise<void>;
}

const StoreContext = createContext<Store | null>(null);

function loadSession(): Session | null {
  try {
    const raw = localStorage.getItem(SESSION_KEY);
    if (!raw) return null;
    const session = JSON.parse(raw) as Session;
    if (session.registeredPersona) {
      const p = session.registeredPersona;
      return p.id === session.personaId && p.company.inn === p.id && p.company.name ? session : null;
    }
    return PERSONAS.some((p) => p.id === session.personaId) ? session : null;
  } catch {
    return null;
  }
}

function saveSession(session: Session | null) {
  try {
    if (session) localStorage.setItem(SESSION_KEY, JSON.stringify(session));
    else localStorage.removeItem(SESSION_KEY);
  } catch {
    // приватный режим — сессия живёт до перезагрузки
  }
}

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

export function StoreProvider({ children, bankView = false }: { children: ReactNode; bankView?: boolean }) {
  const [session, setSession] = useState<Session | null>(() => bankView ? null : loadSession());
  const [applications, setApplications] = useState<LoanApplication[]>([]);
  const [online, setOnline] = useState<boolean | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [bkiDown, setBkiDownState] = useState(false);
  const [aiModel, setAiModel] = useState<string | null>(null);
  const appsRef = useRef(applications);
  appsRef.current = applications;
  const persona = session?.registeredPersona ?? personaById(session?.personaId ?? PERSONAS[0].id);
  const scopeRef = useRef({ bankView, inn: persona.company.inn, hasSession: !!session });
  scopeRef.current = { bankView, inn: persona.company.inn, hasSession: !!session };

  useEffect(() => setActor(session?.userName ?? 'Клиент'), [session]);

  const refreshVersion = useRef(0);
  const refresh = useCallback(async () => {
    const version = ++refreshVersion.current;
    const scope = scopeRef.current;
    const current = () => version === refreshVersion.current && scope.inn === scopeRef.current.inn && scope.hasSession === scopeRef.current.hasSession;
    try {
      const list = scope.bankView ? (hasBankToken() ? await bankQueue() : [])
        : scope.hasSession ? await api.companyApplications(scope.inn) : [];
      if (!current()) return;
      setApplications(list);
      setOnline(true);
    } catch (e) {
      if (!current()) return;
      setOnline(false);
      if (!(e instanceof ApiError) || e.status !== 0) setError((e as Error).message);
    }
  }, []);

  // Вход в кабинет выбранной компании (онбординг, «Попробовать как предприниматель», демо-панель): токен клиента заранее
  useEffect(() => {
    if (session) startClientSession(persona.company.inn);
  }, [session, persona]);

  // Кабинет своей (не демо) компании требует пароль заново — выходим, онбординг спросит пароль
  useEffect(() => {
    const onAuth = (e: Event) => {
      if (session && (e as CustomEvent<string>).detail === persona.company.inn) {
        saveSession(null);
        setSession(null);
      }
    };
    window.addEventListener(CLIENT_AUTH_EVENT, onAuth);
    return () => window.removeEventListener(CLIENT_AUTH_EVENT, onAuth);
  }, [session, persona]);

  // Смена компании или раздела — сразу перечитываем список. Первую загрузку делает опрос ниже:
  // второй запрос при открытии страницы только тратит лимит чтений (RateLimits:ReadsPerMinute)
  const scopeKey = `${bankView}|${session?.personaId ?? ''}`;
  const loadedScope = useRef(scopeKey);
  useEffect(() => {
    if (loadedScope.current === scopeKey) return;
    loadedScope.current = scopeKey;
    setApplications([]);
    void refresh();
  }, [scopeKey, refresh]);

  // Опрос: часто, пока заявки едут по конвейеру; редко в покое
  useEffect(() => {
    let timer: number;
    let active = true;
    const tick = async () => {
      await refresh();
      if (!active) return;
      const busy = appsRef.current.some((a) => IN_FLIGHT.has(a.status));
      if (active) timer = window.setTimeout(tick, busy ? 1000 : 4000);
    };
    void tick();
    return () => { active = false; window.clearTimeout(timer); };
  }, [refresh]);

  useEffect(() => {
    if (bankView) return;
    api
      .aiStatus()
      .then((s) => setAiModel(s.llmAvailable ? (s.model ?? 'LLM') : null))
      .catch(() => setAiModel(null));
  }, [bankView, online]);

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

  const store = useMemo<Store>(() => {
    const inn = persona.company.inn;
    return {
      session,
      persona,
      personaId: persona.id,
      login: (s) => {
        saveSession(s);
        setSession(s);
      },
      logout: () => {
        clearClientSession(inn);
        saveSession(null);
        setSession(null);
      },
      switchCompany: (id) => {
        const p = personaById(id);
        const next = { personaId: p.id, userName: p.user.name, role: p.user.role };
        saveSession(next);
        setSession(next);
      },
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
      aiModel,
      submit: async (input) => {
        let id = '';
        await run(async () => {
          id = (await api.submit(inn, input, requestId())).id;
        });
        return id;
      },
      uploadStatement: (id, file) => run(() => api.uploadStatement(inn, id, file)),
      uploadDocument: (id, file) => run(() => api.uploadDocument(inn, id, file)),
      acceptOffer: (id) => run(() => api.acceptOffer(inn, id)),
      sign: (id) => run(() => api.sign(inn, id)),
      cancel: (id) => run(() => api.cancel(inn, id)),
      underwriterDecide: (id, outcome, comment, terms) => run(() => api.decide(id, outcome, comment, terms)),
      returnForRework: (id, comment) => run(() => api.returnForRework(id, comment)),
      retryPipeline: (id) => run(() => api.retryPipeline(id)),
      reset: () => run(() => api.reset()),
    };
  }, [session, persona, applications, online, error, refresh, bkiDown, aiModel, run]);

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
  const [loadError, setLoadError] = useState('');
  const [attempt, setAttempt] = useState(0);
  useEffect(() => {
    let generation = 0;
    const load = () => {
      const current = ++generation;
      setLoadError('');
      setChecked(false);
      setName(null);
      setRoles([]);
      if (!hasBankToken()) {
        setName(null);
        setRoles([]);
        setChecked(true);
        return;
      }
      api
        .bankMe()
        .then((me) => {
          if (current !== generation) return;
          setName(me.name);
          setRoles(me.roles ?? [me.role]);
        })
        .catch((e: Error) => { if (current === generation && hasBankToken()) setLoadError(e.message); })
        .finally(() => { if (current === generation) setChecked(true); });
    };
    void load();
    window.addEventListener(BANK_AUTH_EVENT, load);
    return () => { generation++; window.removeEventListener(BANK_AUTH_EVENT, load); };
  }, [attempt]);
  return {
    name,
    roles,
    /** Решения по заявкам — только аналитик; лента — маркетинг */
    isUnderwriter: roles.includes('underwriter'),
    isMarketing: roles.includes('marketing'),
    isManager: roles.includes('manager'),
    checked, loadError, retry: () => setAttempt(value => value + 1),
    login: (login: string, password: string) => api.bankLogin(login, password),
    logout: () => setBankToken(null),
  };
}

