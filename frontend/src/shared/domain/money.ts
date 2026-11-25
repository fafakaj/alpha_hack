const rub = new Intl.NumberFormat('ru-RU', { maximumFractionDigits: 0 });

export function formatRub(value: number): string {
  return `${rub.format(Math.round(value))} ₽`;
}

/** 1 250 000 → «1,25 млн ₽» */
export function formatRubShort(value: number): string {
  const abs = Math.abs(value);
  const sign = value < 0 ? '−' : '';
  if (abs >= 1_000_000) return `${sign}${trim(abs / 1_000_000)} млн ₽`;
  if (abs >= 1_000) return `${sign}${Math.round(abs / 1_000)} тыс. ₽`;
  return `${sign}${Math.round(abs)} ₽`;
}

function trim(n: number): string {
  return n.toLocaleString('ru-RU', { maximumFractionDigits: n >= 10 ? 1 : 2 });
}

export function formatPercent(rate: number): string {
  return `${(rate * 100).toLocaleString('ru-RU', { maximumFractionDigits: 1 })}%`;
}

export function monthsWord(n: number): string {
  const mod10 = n % 10;
  const mod100 = n % 100;
  if (mod10 === 1 && mod100 !== 11) return 'месяц';
  if (mod10 >= 2 && mod10 <= 4 && (mod100 < 12 || mod100 > 14)) return 'месяца';
  return 'месяцев';
}

export function formatDate(ts: number | string): string {
  return new Date(ts).toLocaleDateString('ru-RU', { day: 'numeric', month: 'long' });
}

/** «26 ноября, 14:05» — для журнала действий */
export function formatMoment(ts: number | string): string {
  return `${formatDate(ts)}, ${new Date(ts).toLocaleTimeString('ru-RU', { hour: '2-digit', minute: '2-digit' })}`;
}

export function formatTime(ts: number): string {
  return new Date(ts).toLocaleTimeString('ru-RU', { hour: '2-digit', minute: '2-digit', second: '2-digit' });
}
