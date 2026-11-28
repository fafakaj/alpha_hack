/** Сколько заявка ждёт агента: минуты — только пока их мало */
export function waitingText(minutes: number): string {
  if (minutes < 60) return `ждёт ${minutes} мин.`;
  if (minutes < 1440) return `ждёт ${Math.floor(minutes / 60)} ч.`;
  return `ждёт ${Math.floor(minutes / 1440)} дн.`;
}
