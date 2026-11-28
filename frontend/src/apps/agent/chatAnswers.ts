import { formatDate, formatRub } from '../../shared/domain/money';
import { STATUS_LABEL } from '../../shared/domain/status';
import { appUrl, clientName, type Application, type Mandate } from './api';
import type { Portfolio } from './main';
import { waitingText } from './waiting';

/**
 * Ответы Альфакота в кабинете агента. Всё, что видно в кабинете (задачи, заявки, клиенты, вознаграждение),
 * Альфакот берёт из данных кабинета, без модели. Подбор условий по описанию клиента идёт в ИИ-сервис агента
 * (POST /clients/{inn}/proposals) — его вызывает панель чата, когда ответ просит `propose`.
 */
export interface ChatAction {
  label: string;
  /** Перейти по адресу кабинета */
  to?: string;
  /** Задать вопрос заново, уже с выбранным клиентом */
  ask?: { text: string; inn: string };
}
export interface ChatReply {
  text: string;
  steps: string[];
  actions: ChatAction[];
  /** Подобрать условия моделью для клиента по тексту агента */
  propose?: { inn: string; text: string };
}

const TURN: Record<Application['nextStep']['turn'], string> = {
  AGENT: 'Ваш ход',
  CLIENT: 'Ход клиента',
  BANK: 'Ход банка',
  NOBODY: 'Заявка завершена',
};

/** Клиенты, для которых агент может готовить заявки */
export function preparable(clients: Mandate[]): Mandate[] {
  return clients.filter((c) => c.status === 'ACTIVE' && c.rights.includes('PREPARE_APPLICATIONS'));
}

function plural(n: number, one: string, few: string, many: string) {
  const m10 = n % 10;
  const m100 = n % 100;
  if (m10 === 1 && m100 !== 11) return one;
  if (m10 >= 2 && m10 <= 4 && (m100 < 12 || m100 > 14)) return few;
  return many;
}

/** Клиент, названный в вопросе: по ИНН или по слову из названия («Зерно», «ВолгаТранс») */
function mentionedClient(text: string, clients: Mandate[]): Mandate | undefined {
  const lower = text.toLowerCase();
  const byInn = clients.find((c) => lower.includes(c.companyInn));
  if (byInn) return byInn;
  return clients.find((c) =>
    [c.companyShortName, c.companyName]
      .filter((n): n is string => !!n)
      .flatMap((n) => n.replace(/[«»"'()]/g, ' ').split(/\s+/))
      .filter((w) => w.length >= 4 && !/^(ооо|зао|пао|ип)$/i.test(w))
      .some((w) => lower.includes(w.toLowerCase())),
  );
}

export function answer(question: string, data: Portfolio, inn?: string): ChatReply {
  const text = question.trim();
  const q = text.toLowerCase();
  const apps = data.applications;

  // Номер заявки: «A-1004», «а1004», «заявка 1004»
  const num = /(?:^|[^\p{L}\d])[аa]?-?\s?(\d{4,})/iu.exec(q)?.[1];
  const byNumber = num ? apps.find((a) => a.number.replace(/\D/g, '') === num) : undefined;
  if (byNumber) {
    const a = byNumber;
    const task = data.tasks.find((t) => t.application.id === a.id);
    return {
      text:
        `${a.number} · ${a.productName}, ${formatRub(a.amount)} на ${a.termMonths} мес., клиент — ${clientName(data.clients, a.companyInn)}. ` +
        `Статус: ${STATUS_LABEL[a.status].toLowerCase()}. ${TURN[a.nextStep.turn]}: ${a.nextStep.title.toLowerCase()}` +
        (task ? ` (${waitingText(task.waitingMinutes)})` : '') +
        `. ${a.nextStep.hint}`,
      steps: [`Нашёл заявку ${a.number}`, 'Посмотрел, чей ход'],
      actions: [{ label: `Открыть ${a.number}`, to: appUrl(a) }],
    };
  }
  if (num) {
    return {
      text: `Заявки с номером ${num} среди ваших нет. Проверьте номер — или найдите её поиском в «Задачах и заявках».`,
      steps: ['Поискал среди ваших заявок'],
      actions: [{ label: 'Все заявки', to: '/agent/' }],
    };
  }

  // Подбор условий: сумма, «нужно», «подбери»
  if (/(млн|тыс|₽|руб|нужн|подбер|подобра|услови|кредит на)/.test(q)) {
    const ready = preparable(data.clients);
    const chosen = (inn && ready.find((c) => c.companyInn === inn)) || mentionedClient(q, ready) || (ready.length === 1 ? ready[0] : undefined);
    if (!ready.length) {
      return {
        text: 'Подбирать условия можно для клиента, который дал право готовить заявки. Сейчас такого доступа нет — запросите его в «Клиентах».',
        steps: ['Проверил доступы'],
        actions: [{ label: 'Клиенты', to: '/agent/clients' }],
      };
    }
    if (!chosen) {
      return {
        text: 'Для какого клиента подобрать условия?',
        steps: ['Проверил доступы'],
        actions: ready.map((c) => ({ label: clientName(data.clients, c.companyInn), ask: { text, inn: c.companyInn } })),
      };
    }
    return { text: '', steps: [], actions: [], propose: { inn: chosen.companyInn, text } };
  }

  if (/(начисл|вознагражд|комисс|заработ|доход|выплат)/.test(q)) {
    const total = data.commissions.reduce((s, c) => s + c.amount, 0);
    const last = [...data.commissions].sort((x, y) => Date.parse(y.accruedAt) - Date.parse(x.accruedAt))[0];
    return {
      text: data.commissions.length
        ? `Начислено ${formatRub(total)} — ${data.commissions.length} ${plural(data.commissions.length, 'начисление', 'начисления', 'начислений')}, последнее ${formatDate(last.accruedAt)}. Вознаграждение начисляется после выдачи кредита клиенту.`
        : 'Начислений пока нет. Вознаграждение появится после того, как банк выдаст кредит по вашей заявке.',
      steps: ['Посмотрел начисления'],
      actions: [{ label: 'Вознаграждение', to: '/agent/commissions' }],
    };
  }

  if (/(предложени|оффер)/.test(q)) {
    return data.offers.length
      ? {
          text: `Банк предлагает вашим клиентам ${data.offers.length} ${plural(data.offers.length, 'предложение', 'предложения', 'предложений')}. ` +
            data.offers.slice(0, 3).map((o) => `${clientName(data.clients, o.companyInn)}: ${o.productName}, ${formatRub(o.amount)}`).join('; ') + '.',
          steps: ['Посмотрел предложения банка'],
          actions: data.offers.slice(0, 3).map((o) => ({
            label: `Заявка: ${clientName(data.clients, o.companyInn)}`,
            to: `/agent/clients/${o.companyInn}/new?offer=${encodeURIComponent(o.id)}`,
          })),
        }
      : { text: 'Сейчас у банка нет предложений для ваших клиентов. Они появятся на главной, как только банк их сделает.', steps: ['Посмотрел предложения банка'], actions: [] };
  }

  if (/(клиент|доступ|мандат|продл|права)/.test(q)) {
    const active = data.clients.filter((c) => c.status === 'ACTIVE');
    const pending = data.clients.filter((c) => c.status === 'PENDING');
    const soon = active.filter((c) => Date.parse(c.validUntil) - Date.now() < 14 * 86400000);
    const parts = [`Действующих доступов: ${active.length}.`];
    if (pending.length) parts.push(`Ждут подтверждения клиента: ${pending.map((c) => clientName(data.clients, c.companyInn)).join(', ')}.`);
    if (soon.length) parts.push(`Скоро истекают: ${soon.map((c) => `${clientName(data.clients, c.companyInn)} (до ${formatDate(c.validUntil)})`).join(', ')} — запросите продление.`);
    return { text: parts.join(' '), steps: ['Проверил доступы'], actions: [{ label: 'Клиенты', to: '/agent/clients' }] };
  }

  if (/(что|начать|задач|сделать|сначала|срочн|ждут|ждёт|ход|сегодня|план)/.test(q)) {
    const tasks = [...data.tasks].sort((x, y) => y.waitingMinutes - x.waitingMinutes);
    if (!tasks.length) {
      return {
        text: 'Сейчас ваших действий не ждёт ни одна заявка — всё на стороне клиентов и банка. Можно подобрать условия новому клиенту: опишите, что ему нужно.',
        steps: ['Посмотрел задачи'],
        actions: [],
      };
    }
    const [first, ...rest] = tasks;
    return {
      text:
        `Ваших действий ждут ${tasks.length} ${plural(tasks.length, 'заявка', 'заявки', 'заявок')}. ` +
        `Начните с ${first.application.number} (${clientName(data.clients, first.application.companyInn)}): ${first.step.title.toLowerCase()}, ${waitingText(first.waitingMinutes)}. ${first.step.hint}` +
        (rest.length ? ` Дальше: ${rest.slice(0, 2).map((t) => `${t.application.number} — ${t.step.title.toLowerCase()}`).join('; ')}.` : ''),
      steps: ['Посмотрел задачи', 'Расставил по времени ожидания'],
      actions: tasks.slice(0, 3).map((t) => ({ label: `Открыть ${t.application.number}`, to: appUrl(t.application) })),
    };
  }

  return {
    text:
      'Я подскажу, с чего начать, найду заявку по номеру, расскажу про доступы и вознаграждение. ' +
      'А если опишете, что нужно клиенту («2 млн на оборудование на 24 месяца»), подберу условия и подготовлю черновик — отправите вы сами.',
    steps: [],
    actions: [],
  };
}
