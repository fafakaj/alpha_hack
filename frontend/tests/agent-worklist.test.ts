// Кабинет агента: порядок заявок («ждут вас» → «в работе» → «завершённые»), фильтры и ответы чата Альфакота
import { describe, expect, it } from 'vitest';
import type { Application, Mandate, Task } from '../src/apps/agent/api';
import type { Portfolio } from '../src/apps/agent/main';
import { answer } from '../src/apps/agent/chatAnswers';
import { NO_FILTERS, groupOf, worklist } from '../src/apps/agent/worklist';

const NOW = Date.parse('2026-11-28T12:00:00Z');
function app(id: string, turn: Application['nextStep']['turn'], status: Application['status'], over: Partial<Application> = {}): Application {
  return {
    id,
    number: 'A-' + id,
    companyInn: '1655526018',
    product: 'EXPRESS',
    productName: 'Экспресс-кредит',
    amount: 500000,
    termMonths: 12,
    purpose: 'Оборудование',
    status,
    createdAt: '2026-11-20T10:00:00Z',
    updatedAt: '2026-11-27T10:00:00Z',
    nextStep: { turn, title: 'Шаг', hint: 'Подсказка', yours: turn === 'AGENT' },
    agent: { revision: 1 },
    ...over,
  } as Application;
}
const apps = [
  app('1001', 'NOBODY', 'DISBURSED', { updatedAt: '2026-11-28T11:00:00Z' }),
  app('1004', 'CLIENT', 'AWAITING_CLIENT', { amount: 2000000, updatedAt: '2026-11-26T10:00:00Z' }),
  app('1005', 'AGENT', 'DRAFT', { product: 'GROWTH', productName: 'Кредит на развитие', amount: 6000000 }),
  app('1006', 'AGENT', 'DRAFT', { companyInn: '6316159084' }),
  app('1007', 'BANK', 'UNDERWRITING', { updatedAt: '2026-11-28T09:00:00Z' }),
];
const tasks = [
  { application: apps[2], waitingMinutes: 10 },
  { application: apps[3], waitingMinutes: 300 },
];
const search = (a: Application) => `${a.number} ${a.productName}`;

describe('порядок заявок агента', () => {
  it('сверху ждущие агента (дольше ждёт — выше), ниже в работе (свежие выше), внизу завершённые', () => {
    const groups = worklist(apps, tasks, NO_FILTERS, search, NOW);
    expect(groups.map((g) => g.group)).toEqual(['now', 'work', 'done']);
    expect(groups.map((g) => g.items.map((a) => a.id))).toEqual([['1006', '1005'], ['1007', '1004'], ['1001']]);
  });
  it('завершённой считается и отклонённая, даже если ход не помечен', () => {
    expect(groupOf(app('1', 'CLIENT', 'REJECTED'))).toBe('done');
  });
  it('фильтры: чей ход, клиент, продукт, поиск; пустые группы не показываются', () => {
    expect(worklist(apps, tasks, { ...NO_FILTERS, turn: 'AGENT' }, search, NOW).map((g) => g.group)).toEqual(['now']);
    expect(worklist(apps, tasks, { ...NO_FILTERS, client: '6316159084' }, search, NOW)[0].items.map((a) => a.id)).toEqual(['1006']);
    expect(worklist(apps, tasks, { ...NO_FILTERS, product: 'GROWTH' }, search, NOW)[0].items.map((a) => a.id)).toEqual(['1005']);
    expect(worklist(apps, tasks, { ...NO_FILTERS, q: 'a-1007' }, search, NOW)[0].items.map((a) => a.id)).toEqual(['1007']);
    expect(worklist(apps, tasks, { ...NO_FILTERS, q: 'нет такой' }, search, NOW)).toEqual([]);
  });
  it('сортировка внутри группы: крупные сверху', () => {
    const groups = worklist(apps, tasks, { ...NO_FILTERS, sort: 'amount' }, search, NOW);
    expect(groups[0].items.map((a) => a.id)).toEqual(['1005', '1006']);
  });
});

const clients: Mandate[] = [
  { id: 'm1', companyInn: '1655526018', companyShortName: 'Кофейня «Зерно»', status: 'ACTIVE', validUntil: '2027-02-26', rights: ['VIEW_APPLICATIONS', 'PREPARE_APPLICATIONS'] },
  { id: 'm2', companyInn: '6316159084', companyShortName: 'ООО «ВолгаТрансЛогистик»', status: 'ACTIVE', validUntil: '2027-02-26', rights: ['VIEW_APPLICATIONS', 'PREPARE_APPLICATIONS'] },
];
const data = {
  me: { name: 'Ирина Соколова', organization: 'Брокер «Опора»' },
  offers: [],
  applications: apps,
  clients,
  tasks: tasks.map((t) => ({ ...t, step: { turn: 'AGENT', title: 'Клиент вернул заявку', hint: 'Исправьте условия.', yours: true } })) as Task[],
  commissions: [{ id: 'c1', trancheNo: 1, applicationId: '1001', baseAmount: 300000, amount: 1500, accruedAt: '2026-11-27T10:00:00Z', rate: 0.005 }],
  notifications: { unread: 0, items: [] },
} as unknown as Portfolio;

describe('чат Альфакота у агента', () => {
  it('«с чего начать» — самая долгая задача первой, с кнопками перехода', () => {
    const r = answer('С чего начать сегодня?', data);
    expect(r.text).toContain('Начните с A-1006');
    expect(r.actions[0]).toEqual({ label: 'Открыть A-1006', to: '/agent/clients/6316159084/applications/1006' });
  });
  it('заявка по номеру — статус и чей ход', () => {
    const r = answer('где заявка а-1004?', data);
    expect(r.text).toContain('A-1004');
    expect(r.text).toContain('Ход клиента');
  });
  it('неизвестный номер — честно говорит, что такой нет', () => {
    expect(answer('Где заявка A-9999?', data).text).toContain('нет');
  });
  it('вознаграждение — сумма начислений', () => {
    expect(answer('Сколько мне начислено?', data).text.replace(/\s/g, ' ')).toContain('1 500 ₽');
  });
  it('подбор условий: клиент назван — идём в ИИ-сервис агента; не назван — спрашиваем, для кого', () => {
    expect(answer('Зерно: нужно 2 млн на оборудование', data).propose).toEqual({ inn: '1655526018', text: 'Зерно: нужно 2 млн на оборудование' });
    const ask = answer('Нужно 2 млн на оборудование', data);
    expect(ask.propose).toBeUndefined();
    expect(ask.actions.map((a) => a.ask?.inn)).toEqual(['1655526018', '6316159084']);
    expect(answer('Нужно 2 млн на оборудование', data, '6316159084').propose?.inn).toBe('6316159084');
  });
});
