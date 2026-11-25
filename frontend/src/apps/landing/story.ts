// Сюжет лендинга и интро — демо-кофейня «Зерно». Цифры статические и подписаны как пример (J4-R3): лендинг не ходит в API кабинетов.
// Настоящий прогноз зависит от сегодняшней даты, его владелица видит в кабинете.
import { formatRubShort } from '../../shared/domain/money';

export interface Story {
  balanceToday: number;
  /** Через сколько дней остаток уйдёт в минус */
  daysAhead: number;
  /** Худший минус прогноза, > 0 */
  gap: number;
  /** Лимит овердрафта, который предлагает радар */
  limit: number;
}

/** Прогноз кофейни на 23.11.2026, день составления сюжета */
export const STORY: Story = { balanceToday: 520_000, daysAhead: 8, gap: 402_000, limit: 500_000 };

/** Та же формулировка, что в карточке радара в кабинете (FeedService) */
export const gapText = (s: Story) => `Через ${s.daysAhead} дн. может не хватить ${formatRubShort(s.gap)}`;
export const limitText = (s: Story) => `Овердрафт на ${formatRubShort(s.limit)} уже рассчитан`;
