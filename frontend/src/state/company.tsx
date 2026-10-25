// Данные компании для кабинета — только из API: реестр, обороты, прогноз и радар, персональная лента.
// Одна загрузка на кабинет (контекст), обновление — когда меняются статусы заявок (выдача закрывает разрыв).
import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { api, INDUSTRY_FROM_API, type FeedItem, type FeedResult } from '../api/client';
import { fromDto, type CashflowForecast } from '../domain/cashflow';
import { defaultRequest } from '../domain/demo';
import type { Company, DemoCompany } from '../domain/types';
import { useStore } from './store';

export interface CompanyData {
  inn: string;
  company: Company;
  userName: string;
  businessAgeMonths: number;
  /** Банк видит обороты: клиент РКО. Иначе понадобится выписка */
  bankSeesTurnover: boolean;
  averageMonthlyTurnover: number;
  balanceToday: number;
  forecast: CashflowForecast | null;
  radar: { amount: number; coversGap: boolean } | null;
  activeOverdraft: { amount: number; number: string } | null;
  feed: FeedResult | null;
  demoRequest: DemoCompany['demoRequest'];
  /** Отметить клик по карточке ленты (журнал для метрик пилота) */
  trackClick(item: FeedItem): void;
  reload(): void;
}

const CompanyContext = createContext<CompanyData | null>(null);

export function CompanyProvider({ children, fallback }: { children: ReactNode; fallback: ReactNode }) {
  const { session, applications } = useStore();
  const inn = session?.inn ?? '';
  const [data, setData] = useState<Omit<CompanyData, 'trackClick' | 'reload'> | null>(null);
  const [version, setVersion] = useState(0);
  const seen = useRef(new Set<string>());
  // Статусы заявок — ключ обновления: выдача овердрафта меняет радар и ленту
  const statusKey = applications.map((a) => `${a.id}:${a.status}`).join(',');

  useEffect(() => {
    if (!inn) return;
    let alive = true;
    Promise.all([api.companyProfile(inn), api.cashflow(inn), api.feed(inn).catch(() => null)])
      .then(([profile, cashflow, feed]) => {
        if (!alive) return;
        const r = profile.registration;
        setData({
          inn,
          company: { ...r, industry: INDUSTRY_FROM_API[r.industry] ?? 'retail' },
          userName: session?.userName ?? r.director,
          businessAgeMonths: profile.businessAgeMonths,
          bankSeesTurnover: profile.bankSeesTurnover,
          averageMonthlyTurnover: profile.averageMonthlyTurnover,
          balanceToday: profile.balanceToday,
          forecast: fromDto(cashflow),
          radar: cashflow.radarOffer ? { amount: cashflow.radarOffer.amount, coversGap: cashflow.radarOffer.coversGap } : null,
          activeOverdraft: cashflow.activeOverdraft ? { amount: cashflow.activeOverdraft.amount, number: cashflow.activeOverdraft.number } : null,
          feed,
          demoRequest: defaultRequest(inn),
        });
      })
      .catch(() => alive && setData((d) => (d?.inn === inn ? d : null)));
    return () => {
      alive = false;
    };
  }, [inn, session?.userName, statusKey, version]);

  // Журнал показов: каждая карточка — один раз за сессию вкладки
  useEffect(() => {
    if (!data?.feed) return;
    const fresh = data.feed.items.filter((i) => !seen.current.has(`${data.inn}:${i.id}`));
    if (fresh.length === 0) return;
    fresh.forEach((i) => seen.current.add(`${data.inn}:${i.id}`));
    void api.feedEvents(data.inn, fresh.map((i) => ({ itemId: i.id, itemKind: i.kind, type: 'IMPRESSION' as const }))).catch(() => undefined);
  }, [data]);

  const trackClick = useCallback(
    (item: FeedItem) => void api.feedEvents(inn, [{ itemId: item.id, itemKind: item.kind, type: 'CLICK' }]).catch(() => undefined),
    [inn],
  );
  const reload = useCallback(() => setVersion((v) => v + 1), []);
  const value = useMemo(() => (data && data.inn === inn ? { ...data, trackClick, reload } : null), [data, inn, trackClick, reload]);

  if (!value) return <>{fallback}</>;
  return <CompanyContext.Provider value={value}>{children}</CompanyContext.Provider>;
}

/** Компания текущей сессии. Доступно внутри кабинета (CompanyProvider) */
export function useCompany(): CompanyData {
  const value = useContext(CompanyContext);
  if (!value) throw new Error('useCompany outside CompanyProvider');
  return value;
}
