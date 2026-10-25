// Сюжет лендинга и интро — кофейня «Зерно». Цифры те же, что увидит её владелица в кабинете: из GET /companies/{inn}/cashflow.
// Прогноз зависит от сегодняшней даты, поэтому статичные цифры — только запасной вариант, пока API не ответил.
import { useEffect, useState } from 'react';
import { api } from '../api/client';
import { formatRubShort } from './money';

export const STORY_INN = '165552601875';

export interface Story {
  balanceToday: number;
  /** Через сколько дней остаток уйдёт в минус */
  daysAhead: number;
  /** Худший минус прогноза, > 0 */
  gap: number;
  /** Лимит овердрафта, который предлагает радар */
  limit: number;
}

const FALLBACK: Story = { balanceToday: 520_000, daysAhead: 8, gap: 402_000, limit: 500_000 };

let loading: Promise<Story> | null = null;

function loadStory(): Promise<Story> {
  loading ??= api.cashflow(STORY_INN).then((dto) => {
    const today = dto.points.filter((p) => !p.isForecast).at(-1)?.balance;
    if (!dto.gap || !dto.radarOffer || today === undefined) return FALLBACK;
    return { balanceToday: today, daysAhead: dto.gap.daysAhead, gap: dto.gap.amount, limit: dto.radarOffer.amount };
  });
  return loading;
}

export function useStory(): Story {
  const [story, setStory] = useState(FALLBACK);
  useEffect(() => {
    let alive = true;
    loadStory()
      .then((s) => alive && setStory(s))
      .catch(() => (loading = null));
    return () => {
      alive = false;
    };
  }, []);
  return story;
}

/** Та же формулировка, что в карточке радара в кабинете (FeedService) */
export const gapText = (s: Story) => `Через ${s.daysAhead} дн. может не хватить ${formatRubShort(s.gap)}`;
export const limitText = (s: Story) => `Овердрафт на ${formatRubShort(s.limit)} уже рассчитан`;
