// Состояние прототипа. Пока бэкенда нет, конвейер симулируется здесь же:
// таймер двигает заявку по тем же статусам и правилам, что описаны для core-worker.
import { createContext, useCallback, useContext, useEffect, useMemo, useReducer, type ReactNode } from 'react';
import { personaById } from '../domain/personas';
import { engine, makeOffer, type LoanRequest } from '../domain/scoring';
import { assertCanMove } from '../domain/status';
import type { AppStatus, Decision, LoanApplication, ProductId } from '../domain/types';

interface State {
  personaId: string;
  applications: LoanApplication[];
  bkiDown: boolean;
  seq: number;
}

type Action =
  | { type: 'persona'; personaId: string }
  | { type: 'bki'; down: boolean }
  | { type: 'create'; app: LoanApplication }
  | { type: 'update'; id: string; patch: (a: LoanApplication) => LoanApplication }
  | { type: 'reset'; state: State };

const STORAGE_KEY = 'alfa-vovremya-v2';
const TICK_MS = 1400;

function reducer(state: State, action: Action): State {
  switch (action.type) {
    case 'persona':
      return { ...state, personaId: action.personaId };
    case 'bki':
      return { ...state, bkiDown: action.down };
    case 'create':
      return { ...state, seq: state.seq + 1, applications: [action.app, ...state.applications] };
    case 'update':
      return { ...state, applications: state.applications.map((a) => (a.id === action.id ? action.patch(a) : a)) };
    case 'reset':
      return action.state;
  }
}

function move(app: LoanApplication, to: AppStatus, actor: string, note?: string, extra?: Partial<LoanApplication>): LoanApplication {
  assertCanMove(app.status, to);
  const now = Date.now();
  return { ...app, ...extra, status: to, updatedAt: now, events: [...app.events, { at: now, from: app.status, to, actor, note }] };
}

function requestOf(app: LoanApplication): LoanRequest {
  return { productId: app.productId, amount: app.amount, termMonths: app.termMonths, collateral: app.collateral, umbrella: app.umbrella };
}

function initialState(): State {
  const factory = personaById('factory');
  const req = { ...factory.demoRequest, collateral: true, umbrella: false };
  const decision = engine.decide(factory, req);
  const t = Date.now() - 3 * 3600_000;
  const seeded: LoanApplication = {
    id: 'A-1001',
    personaId: 'factory',
    productId: req.productId,
    amount: req.amount,
    termMonths: req.termMonths,
    purpose: factory.demoRequest.purpose,
    collateral: true,
    umbrella: false,
    status: decision.outcome,
    createdAt: t,
    updatedAt: t + 60_000,
    documents: ['Выписка ЕГРН на цех', 'Отчёт об оценке залога'],
    enrichmentRetries: 0,
    source: 'manual',
    decision,
    events: [
      { at: t, from: null, to: 'SUBMITTED', actor: factory.user.name },
      { at: t + 10_000, from: 'SUBMITTED', to: 'VALIDATION', actor: 'Конвейер' },
      { at: t + 20_000, from: 'VALIDATION', to: 'ENRICHMENT', actor: 'Конвейер' },
      { at: t + 40_000, from: 'ENRICHMENT', to: 'SCORING', actor: 'Конвейер' },
      { at: t + 60_000, from: 'SCORING', to: decision.outcome, actor: 'Конвейер', note: 'Сумма выше лимита автоматического решения' },
    ],
  };
  return { personaId: 'coffee', applications: [seeded], bkiDown: false, seq: 1002 };
}

function loadState(): State {
  try {
    const raw = localStorage.getItem(STORAGE_KEY);
    if (raw) return JSON.parse(raw) as State;
  } catch {
    // хранилище недоступно — работаем в памяти
  }
  return initialState();
}

export interface NewApplication {
  productId: ProductId;
  amount: number;
  termMonths: number;
  purpose: string;
  collateral: boolean;
  umbrella: boolean;
  source: LoanApplication['source'];
}

interface Store extends State {
  setPersona(id: string): void;
  setBkiDown(down: boolean): void;
  submit(input: NewApplication): string;
  uploadDocument(id: string, name: string): void;
  acceptOffer(id: string): void;
  sign(id: string): void;
  cancel(id: string): void;
  underwriterDecide(id: string, outcome: 'APPROVED' | 'COUNTER_OFFER' | 'REJECTED' | 'NEED_INFO', comment: string): void;
  reset(): void;
}

const StoreContext = createContext<Store | null>(null);

export function StoreProvider({ children }: { children: ReactNode }) {
  const [state, dispatch] = useReducer(reducer, undefined, loadState);

  useEffect(() => {
    try {
      localStorage.setItem(STORAGE_KEY, JSON.stringify(state));
    } catch {
      // не критично для прототипа
    }
  }, [state]);

  // Конвейер: асинхронные шаги, как в core-worker
  useEffect(() => {
    const timer = setInterval(() => {
      for (const app of state.applications) {
        const persona = personaById(app.personaId);
        const update = (patch: (a: LoanApplication) => LoanApplication) => dispatch({ type: 'update', id: app.id, patch });
        switch (app.status) {
          case 'SUBMITTED':
            update((a) => move(a, 'VALIDATION', 'Конвейер'));
            break;
          case 'VALIDATION':
            if (!persona.hasStatements && !app.documents.some((d) => d.startsWith('Выписка'))) {
              update((a) => move(a, 'NEED_INFO', 'Конвейер', 'Нет данных об оборотах: компания не обслуживается в банке'));
            } else {
              update((a) => move(a, 'ENRICHMENT', 'Конвейер'));
            }
            break;
          case 'ENRICHMENT':
            if (state.bkiDown) {
              update((a) => ({ ...a, enrichmentRetries: a.enrichmentRetries + 1, updatedAt: Date.now() }));
            } else {
              const note = app.enrichmentRetries > 0 ? `БКИ ответило после ${app.enrichmentRetries} повторов` : 'ЕГРЮЛ, ГИР БО, «Прозрачный бизнес», БКИ, обороты';
              update((a) => move(a, 'SCORING', 'Конвейер', note));
            }
            break;
          case 'SCORING': {
            const decision = engine.decide(persona, requestOf(app));
            const note = decision.outcome === 'MANUAL_REVIEW' ? 'Нужен взгляд аналитика' : `Балл ${decision.score}, класс ${decision.riskClass}`;
            update((a) => move(a, decision.outcome, 'Движок решений', note, { decision }));
            break;
          }
          case 'SIGNING':
            update((a) => move(a, 'DISBURSED', 'АБС (симуляция)', 'Договор зарегистрирован, средства зачислены'));
            break;
        }
      }
    }, TICK_MS);
    return () => clearInterval(timer);
  }, [state.applications, state.bkiDown]);

  const submit = useCallback(
    (input: NewApplication) => {
      const persona = personaById(state.personaId);
      const id = `A-${state.seq}`;
      const now = Date.now();
      dispatch({
        type: 'create',
        app: {
          id,
          personaId: persona.id,
          ...input,
          status: 'SUBMITTED',
          createdAt: now,
          updatedAt: now,
          documents: [],
          enrichmentRetries: 0,
          events: [{ at: now, from: null, to: 'SUBMITTED', actor: persona.user.name, note: input.source === 'radar' ? 'Из карточки радара в ленте' : undefined }],
        },
      });
      return id;
    },
    [state.personaId, state.seq],
  );

  const actor = useCallback((app: LoanApplication) => personaById(app.personaId).user.name, []);

  const store = useMemo<Store>(
    () => ({
      ...state,
      setPersona: (personaId) => dispatch({ type: 'persona', personaId }),
      setBkiDown: (down) => dispatch({ type: 'bki', down }),
      submit,
      uploadDocument: (id, name) =>
        dispatch({ type: 'update', id, patch: (a) => move({ ...a, documents: [...a.documents, name] }, 'VALIDATION', actor(a), `Загружен документ: ${name}`) }),
      acceptOffer: (id) => dispatch({ type: 'update', id, patch: (a) => move(a, 'OFFER_ACCEPTED', actor(a)) }),
      sign: (id) => dispatch({ type: 'update', id, patch: (a) => move(a, 'SIGNING', actor(a), 'Оферта подписана (в целевом решении — с подтверждением)') }),
      cancel: (id) => dispatch({ type: 'update', id, patch: (a) => move(a, 'CANCELLED', actor(a)) }),
      underwriterDecide: (id, outcome, comment) =>
        dispatch({
          type: 'update',
          id,
          patch: (a) => {
            const prev = a.decision ?? engine.decide(personaById(a.personaId), requestOf(a));
            const decision: Decision = { ...prev, decidedBy: 'underwriter', outcome: outcome === 'NEED_INFO' ? prev.outcome : outcome };
            if (outcome === 'APPROVED') decision.offer = makeOffer(a.amount, a.termMonths, prev.offer?.rate ?? 0.2);
            if (outcome === 'COUNTER_OFFER') decision.offer = makeOffer(Math.min(prev.limit, a.amount * 0.7), a.termMonths, prev.offer?.rate ?? 0.2);
            if (outcome === 'REJECTED') decision.offer = undefined;
            return move(a, outcome, 'Андеррайтер Е. Волкова', comment || undefined, { decision });
          },
        }),
      reset: () => dispatch({ type: 'reset', state: initialState() }),
    }),
    [state, submit, actor],
  );

  return <StoreContext.Provider value={store}>{children}</StoreContext.Provider>;
}

export function useStore(): Store {
  const store = useContext(StoreContext);
  if (!store) throw new Error('useStore outside StoreProvider');
  return store;
}
