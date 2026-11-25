// Состояние кабинета. Источник правды — API бэкенда: заявки, решения, статусы конвейера.
// Локально храним «сессию» (какая компания зашла); токен кабинета компании — в api/client.ts.
import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { api, CLIENT_AUTH_EVENT, startClientSession } from '../api';
import { ApiError, setActor } from '../../../shared/api/http';
import type { SubmitInput } from '../../../shared/api/dto';
import { PERSONAS, personaById } from '../../../shared/domain/personas';
import type { LoanApplication } from '../../../shared/domain/types';

export interface Session {
  personaId: string;
  userName: string;
  role: string;
}

const SESSION_KEY = 'alfa-vovremya-session';
const IN_FLIGHT = new Set(['SUBMITTED', 'VALIDATION', 'ENRICHMENT', 'SCORING', 'SIGNING']);

interface Store {
  session: Session | null;
  /** Персона текущей сессии */
  personaId: string;
  login(session: Session): void;
  logout(): void;
  switchCompany(personaId: string): void;

  /** Заявки своей компании */
  applications: LoanApplication[];
  online: boolean | null;
  error: string | null;
  clearError(): void;
  refresh(): Promise<void>;

  aiModel: string | null;

  submit(input: SubmitInput): Promise<string>;
  uploadStatement(id: string, file: File): Promise<void>;
  uploadDocument(id: string, file: File): Promise<void>;
  acceptOffer(id: string): Promise<void>;
  sign(id: string): Promise<void>;
  cancel(id: string): Promise<void>;
}

const StoreContext = createContext<Store | null>(null);

function loadSession(): Session | null {
  try {
    const raw = localStorage.getItem(SESSION_KEY);
    return raw ? (JSON.parse(raw) as Session) : null;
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

export function StoreProvider({ children }: { children: ReactNode }) {
  const [session, setSession] = useState<Session | null>(loadSession);
  const [applications, setApplications] = useState<LoanApplication[]>([]);
  const [online, setOnline] = useState<boolean | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [aiModel, setAiModel] = useState<string | null>(null);
  const appsRef = useRef(applications);
  appsRef.current = applications;
  const scopeRef = useRef({ inn: personaById(session?.personaId ?? PERSONAS[0].id).company.inn, hasSession: !!session });
  scopeRef.current = { inn: personaById(session?.personaId ?? PERSONAS[0].id).company.inn, hasSession: !!session };

  useEffect(() => setActor(session?.userName ?? 'Клиент'), [session]);

  const refresh = useCallback(async () => {
    try {
      const scope = scopeRef.current;
      if (scope.hasSession) setApplications(await api.companyApplications(scope.inn));
      else setApplications([]);
      setOnline(true);
    } catch (e) {
      setOnline(false);
      if (!(e instanceof ApiError) || e.status !== 0) setError((e as Error).message);
    }
  }, []);

  // Вход в кабинет выбранной компании (онбординг, «Попробовать как предприниматель», демо-панель): токен клиента заранее
  useEffect(() => {
    if (session) startClientSession(personaById(session.personaId).company.inn);
  }, [session]);

  // Кабинет своей (не демо) компании требует пароль заново — выходим, онбординг спросит пароль
  useEffect(() => {
    const onAuth = (e: Event) => {
      if (session && (e as CustomEvent<string>).detail === personaById(session.personaId).company.inn) {
        saveSession(null);
        setSession(null);
      }
    };
    window.addEventListener(CLIENT_AUTH_EVENT, onAuth);
    return () => window.removeEventListener(CLIENT_AUTH_EVENT, onAuth);
  }, [session]);

  // Смена компании или раздела — сразу перечитываем список. Первую загрузку делает опрос ниже:
  // второй запрос при открытии страницы только тратит лимит чтений (RateLimits:ReadsPerMinute)
  const scopeKey = session?.personaId ?? '';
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

  const store = useMemo<Store>(() => {
    const personaId = session?.personaId ?? PERSONAS[0].id;
    const inn = personaById(personaId).company.inn;
    return {
      session,
      personaId,
      login: (s) => {
        saveSession(s);
        setSession(s);
      },
      logout: () => {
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
      aiModel,
      submit: async (input) => {
        let id = '';
        await run(async () => {
          id = (await api.submit(inn, input, crypto.randomUUID())).id;
        });
        return id;
      },
      uploadStatement: (id, file) => run(() => api.uploadStatement(inn, id, file)),
      uploadDocument: (id, file) => run(() => api.uploadDocument(inn, id, file)),
      acceptOffer: (id) => run(() => api.acceptOffer(inn, id)),
      sign: (id) => run(() => api.sign(inn, id)),
      cancel: (id) => run(() => api.cancel(inn, id)),
    };
  }, [session, applications, online, error, refresh, aiModel, run]);

  return <StoreContext.Provider value={store}>{children}</StoreContext.Provider>;
}

export function useStore(): Store {
  const store = useContext(StoreContext);
  if (!store) throw new Error('useStore outside StoreProvider');
  return store;
}
