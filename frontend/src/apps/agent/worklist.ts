import type { Application, Step, Task } from './api';

/**
 * Порядок заявок агента: сверху — те, что ждут его прямо сейчас, ниже — в работе у клиента или банка,
 * внизу — завершённые. Внутри группы — выбранная сортировка.
 */
export type Group = 'now' | 'work' | 'done';
export type Sort = 'urgent' | 'new' | 'amount';
export type Turn = Step['turn'];

export const GROUP_TITLE: Record<Group, string> = {
  now: 'Ждут вас сейчас',
  work: 'В работе у клиента или банка',
  done: 'Завершённые',
};
export const GROUPS: Group[] = ['now', 'work', 'done'];
const CLOSED = ['REJECTED', 'CANCELLED', 'DISBURSED'];

export function groupOf(a: Pick<Application, 'status' | 'nextStep'>): Group {
  if (a.nextStep.turn === 'NOBODY' || CLOSED.includes(a.status)) return 'done';
  return a.nextStep.turn === 'AGENT' ? 'now' : 'work';
}

export interface Filters {
  q: string;
  turn: Turn | '';
  client: string;
  product: string;
  sort: Sort;
}
export const NO_FILTERS: Filters = { q: '', turn: '', client: '', product: '', sort: 'urgent' };

/** Время ожидания агента по задачам; у заявки без задачи — с последнего изменения */
function waitingMinutes(a: Application, tasks: Map<string, number>, now: number): number {
  return tasks.get(a.id) ?? Math.max(0, Math.round((now - Date.parse(a.updatedAt)) / 60000));
}

function compare(sort: Sort, group: Group, tasks: Map<string, number>, now: number) {
  return (x: Application, y: Application): number => {
    if (sort === 'amount') return y.amount - x.amount;
    if (sort === 'new') return Date.parse(y.createdAt) - Date.parse(x.createdAt);
    // По срочности: кто ждёт агента дольше — выше; в работе и завершённых — недавно изменённые выше
    if (group === 'now') return waitingMinutes(y, tasks, now) - waitingMinutes(x, tasks, now);
    return Date.parse(y.updatedAt) - Date.parse(x.updatedAt);
  };
}

export function worklist(
  apps: Application[],
  tasks: Pick<Task, 'application' | 'waitingMinutes'>[],
  filters: Filters,
  search: (a: Application) => string,
  now = Date.now(),
): { group: Group; items: Application[] }[] {
  const waits = new Map(tasks.map((t) => [t.application.id, t.waitingMinutes]));
  const q = filters.q.trim().toLowerCase();
  const shown = apps.filter(
    (a) =>
      (!filters.turn || a.nextStep.turn === filters.turn) &&
      (!filters.client || a.companyInn === filters.client) &&
      (!filters.product || a.product === filters.product) &&
      (!q || search(a).toLowerCase().includes(q)),
  );
  return GROUPS.map((group) => ({
    group,
    items: shown.filter((a) => groupOf(a) === group).sort(compare(filters.sort, group, waits, now)),
  })).filter((g) => g.items.length > 0);
}
