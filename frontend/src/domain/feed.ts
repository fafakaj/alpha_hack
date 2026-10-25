// Персональная лента: набор синтетических материалов + карточки-триггеры.
// Ранжирование прозрачное: у каждой карточки есть список причин «почему я это вижу».
import type { CashflowForecast } from './cashflow';
import { formatDate, formatRubShort } from './money';
import { productById } from './products';
import type { Industry, LoanApplication, Persona, ProductId } from './types';
import { INDUSTRY_LABEL } from './types';

export type FeedKind = 'radar' | 'status' | 'offer' | 'program' | 'news' | 'insight';

export interface FeedAction {
  label: string;
  to: string;
}

export interface FeedItem {
  id: string;
  kind: FeedKind;
  title: string;
  body: string;
  source?: string;
  action?: FeedAction;
  why: string[];
  weight: number;
}

interface Article {
  id: string;
  kind: 'news' | 'insight' | 'program';
  title: string;
  body: string;
  source: string;
  industries?: Industry[];
  regions?: string[];
  forms?: Array<'ИП' | 'ООО'>;
  minAgeMonths?: number;
  maxAgeMonths?: number;
  months?: number[]; // сезонность публикации
  productHint?: ProductId;
}

// Синтетические материалы. В целевом решении — CMS банка + отраслевые источники.
const ARTICLES: Article[] = [
  {
    id: 'n-horeca-winter',
    kind: 'insight',
    title: 'Кофейни: в ноябре выручка в среднем падает на 10–15%',
    body: 'После тёплого сезона трафик снижается, а фонд оплаты труда остаётся прежним. Заранее договоритесь с поставщиками об отсрочке или держите резерв на 2–3 недели расходов.',
    source: 'Аналитика Альфа Вовремя по оборотам клиентов общепита',
    industries: ['horeca'],
    months: [9, 10],
  },
  {
    id: 'n-horeca-menu',
    kind: 'news',
    title: 'Маркировка: с 1 марта молочная продукция в общепите — только с проверкой кодов',
    body: 'Кафе обязаны сверять коды при приёмке. Штрафы — до 300 тыс. ₽. Проверьте, поддерживает ли ваша касса новый формат.',
    source: 'Отраслевой дайджест (синтетика)',
    industries: ['horeca', 'retail'],
  },
  {
    id: 'n-logistics-fuel',
    kind: 'news',
    title: 'Дизель подорожал на 4% за месяц: как пересчитать тарифы',
    body: 'Перевозчики закладывают топливную надбавку в договоры. Пересчитайте тарифы до продления контрактов на следующий квартал.',
    source: 'Отраслевой дайджест (синтетика)',
    industries: ['logistics'],
  },
  {
    id: 'n-logistics-leasing',
    kind: 'insight',
    title: 'Лизинг или кредит на тягачи: что выгоднее при вашей нагрузке',
    body: 'Когда платежи по долгам выше 25% оборота, банк чаще предлагает меньшую сумму. Удлинение срока снижает платёж и повышает доступный лимит.',
    source: 'Альфа Вовремя',
    industries: ['logistics', 'manufacturing'],
    productHint: 'growth',
  },
  {
    id: 'n-construction-escrow',
    kind: 'news',
    title: 'Подрядчикам: авансы по госконтрактам увеличат до 50%',
    body: 'Изменения коснутся контрактов по 44-ФЗ. Для участия часто нужна банковская гарантия — её можно оформить онлайн.',
    source: 'Отраслевой дайджест (синтетика)',
    industries: ['construction'],
  },
  {
    id: 'n-young-business',
    kind: 'insight',
    title: 'Бизнесу меньше года: как подготовиться к первому кредиту',
    body: 'Ведите все поступления через один расчётный счёт, сдайте первую отчётность и не подавайте заявки во много банков сразу — частые запросы снижают оценку.',
    source: 'Альфа Вовремя',
    maxAgeMonths: 12,
  },
  {
    id: 'n-retail-season',
    kind: 'insight',
    title: 'Дачный сезон: закупку на весну выгоднее финансировать в феврале',
    body: 'Поставщики дают скидки на ранний заказ до 12%. Кредит на 6–9 месяцев гасится выручкой сезона.',
    source: 'Аналитика Альфа Вовремя',
    industries: ['retail'],
    productHint: 'express',
  },
  {
    id: 'n-factory-modern',
    kind: 'news',
    title: 'Фонд развития промышленности открыл приём заявок на модернизацию',
    body: 'Займы под 5% на технологическое перевооружение. Банк может выдать часть финансирования и принять залог оборудования.',
    source: 'Отраслевой дайджест (синтетика)',
    industries: ['manufacturing'],
    productHint: 'secured',
  },
  {
    id: 'p-umbrella',
    kind: 'program',
    title: 'Зонтичное поручительство Корпорации МСП',
    body: 'Покрывает до 50% суммы кредита, если не хватает залога. В калькуляторе видно, как это меняет решение и ставку.',
    source: 'Госпрограммы',
  },
  {
    id: 'p-key-rate',
    kind: 'program',
    title: 'Льготная программа: кредит по ключевой ставке для МСП',
    body: 'С 1 июля 2026 года действует программа финансирования по ставке, равной ключевой. Приоритет — производство и обрабатывающие отрасли.',
    source: 'Госпрограммы',
    industries: ['manufacturing', 'construction'],
  },
  {
    id: 'n-regional-kazan',
    kind: 'news',
    title: 'Татарстан: субсидия на открытие второй точки общепита',
    body: 'Региональный фонд возмещает до 30% затрат на оборудование. Заявки до 15 декабря.',
    source: 'Региональные новости (синтетика)',
    regions: ['Казань'],
  },
  {
    id: 'n-key-rate',
    kind: 'news',
    title: 'Ключевая ставка: что это значит для вашего платежа',
    body: 'При снижении ставки новые кредиты становятся дешевле. Мы пересчитали платежи по продуктам, которые вам подходят.',
    source: 'Альфа Вовремя',
  },
];

export interface FeedInput {
  persona: Persona;
  forecast: CashflowForecast;
  applications: LoanApplication[];
  businessAgeMonths: number;
  /** Предложение радара от банка (API). undefined — посчитать локально, null — предложения нет */
  radar?: { amount: number } | null;
  today?: Date;
}

export function buildFeed({ persona, forecast, applications, businessAgeMonths, radar: bankRadar, today = new Date() }: FeedInput): FeedItem[] {
  const items: FeedItem[] = [];
  const { company } = persona;
  const active = applications.filter((a) => a.personaId === persona.id);
  const openOverdraft = active.some((a) => a.productId === 'overdraft' && !['REJECTED', 'CANCELLED'].includes(a.status));

  // 1. Радар кассового разрыва: сумма = разрыв с запасом, но не больше одобряемого лимита (как на бэкенде)
  // Сумму радара считает только банк (тот же движок решений); пока ответа нет — карточку не показываем
  const radar = forecast.gap && forecast.gap.daysAhead <= 30 && !openOverdraft ? (bankRadar ?? null) : null;
  if (forecast.gap && radar) {
    const g = forecast.gap;
    const causes = [...new Set(g.causes.map((c) => c.name.toLowerCase()))].slice(0, 3).join(', ');
    const cover = radar.amount >= g.amount ? 'закроет разрыв' : 'закроет большую часть разрыва';
    items.push({
      id: 'radar',
      kind: 'radar',
      title: `Через ${g.daysAhead} дн. может не хватить ~${formatRubShort(g.amount)}`,
      body: `${formatDate(g.date.getTime())} по графику: ${causes}. Поступлений к этой дате по прогнозу не хватит. Овердрафт на ${formatRubShort(radar.amount)} уже рассчитан для вас и ${cover} — проценты только за дни в минусе.`,
      action: { label: 'Оформить овердрафт', to: `/app/apply/overdraft?amount=${radar.amount}&source=radar` },
      why: ['Прогноз остатка по вашему счёту на 60 дней', 'Регулярные платежи из выписки', `Сезонность: ${INDUSTRY_LABEL[company.industry].toLowerCase()}`],
      weight: 100,
    });
  }

  // 1б. Структурный отток: овердрафт не поможет, поэтому вместо кредита — совет
  if (forecast.gap?.structural) {
    items.push({
      id: 'structural-outflow',
      kind: 'insight',
      title: `Расходы стабильно выше поступлений: к ${formatDate(forecast.gap.date.getTime())} минус до ${formatRubShort(forecast.gap.amount)}`,
      body: 'Это не временный разрыв, а постоянный отток — овердрафт его не закроет, а только увеличит долг. Посмотрите крупные регулярные платежи и выручку; если нужны деньги на рост выручки, подберите кредит под цель.',
      action: { label: 'Подобрать решение', to: '/app/products' },
      why: ['Прогноз остатка на 60 дней', 'Больше 40% дней в минусе или минус к концу горизонта'],
      weight: 99,
    });
  }

  // 2. Карточки по статусам заявок — лента реагирует на процесс
  const statusCards = active.map(statusCard).filter((c): c is FeedItem => c !== null);
  if (statusCards.length > 2) {
    items.push({
      id: 'status-summary',
      kind: 'status',
      title: `${statusCards.length} заявки ждут вашего внимания`,
      body: statusCards.map((c) => c.title).join(' · '),
      action: { label: 'Мои заявки', to: '/app/applications' },
      why: ['Ваши активные заявки'],
      weight: Math.max(...statusCards.map((c) => c.weight)),
    });
  } else {
    items.push(...statusCards);
  }

  // 3. Материалы, отобранные по профилю
  for (const a of ARTICLES) {
    const why: string[] = [];
    let weight = 10;
    if (a.industries) {
      if (!a.industries.includes(company.industry)) continue;
      why.push(`Ваша отрасль: ${INDUSTRY_LABEL[company.industry].toLowerCase()}`);
      weight += 25;
    }
    if (a.regions) {
      if (!a.regions.includes(company.region)) continue;
      why.push(`Ваш регион: ${company.region}`);
      weight += 20;
    }
    if (a.forms && !a.forms.includes(company.form)) continue;
    if (a.maxAgeMonths !== undefined) {
      if (businessAgeMonths > a.maxAgeMonths) continue;
      why.push(`Бизнесу ${businessAgeMonths} мес.`);
      weight += 30;
    }
    if (a.months) {
      if (!a.months.includes(today.getMonth())) continue;
      why.push('Актуально в этом месяце');
      weight += 15;
    }
    if (a.id === 'p-umbrella') {
      const struggling = active.some((x) => ['REJECTED', 'COUNTER_OFFER', 'MANUAL_REVIEW'].includes(x.status) && !x.umbrella);
      if (struggling) {
        why.push('По вашей заявке есть ограничение — поручительство может помочь');
        weight += 45;
      }
    }
    if (why.length === 0) why.push('Полезно всем предпринимателям');
    items.push({
      id: a.id,
      kind: a.kind,
      title: a.title,
      body: a.body,
      source: a.source,
      action: a.productHint ? { label: 'Рассчитать условия', to: `/app/simulator?product=${a.productHint}` } : a.kind === 'program' ? { label: 'Рассчитать в калькуляторе', to: '/app/simulator' } : undefined,
      why,
      weight,
    });
  }

  return items.sort((x, y) => y.weight - x.weight);
}

function statusCard(app: LoanApplication): FeedItem | null {
  const to = `/app/applications/${app.id}`;
  // Название продукта и сумма в заголовке: при нескольких заявках карточки не сливаются в одинаковые
  const what = `${productById(app.productId).name} на ${formatRubShort(app.decision?.offer?.amount ?? app.amount)}`;
  const base = { id: `status-${app.id}`, kind: 'status' as const, why: [`Ваша заявка ${app.number}`] };
  switch (app.status) {
    case 'NEED_INFO':
      return { ...base, title: 'Банку нужна выписка по счёту', body: 'Загрузите выписку из другого банка за 6 месяцев — после этого продолжим рассмотрение.', action: { label: 'Загрузить', to }, weight: 95 };
    case 'APPROVED':
    case 'COUNTER_OFFER':
      return { ...base, title: app.status === 'APPROVED' ? `${what}: одобрено — осталось подписать` : `${what}: банк предлагает другие условия`, body: 'Посмотрите условия, график платежей и подпишите оферту прямо в кабинете.', action: { label: 'Посмотреть условия', to }, weight: 94 };
    case 'REJECTED':
      return { ...base, title: `${productById(app.productId).name}: разобрали, почему сейчас не получилось`, body: 'В паспорте решения — причины и конкретный план, что сделать, чтобы получить одобрение.', action: { label: 'Открыть паспорт решения', to }, weight: 80 };
    case 'DISBURSED':
      return { ...base, kind: 'offer', title: `${what}: деньги на счёте`, body: 'График платежей — в карточке кредита. Если поступления снизятся, мы предупредим заранее и предложим варианты.', action: { label: 'График платежей', to }, weight: 60 };
    case 'MANUAL_REVIEW':
      return { ...base, title: `${what}: заявку смотрит кредитный аналитик`, body: 'Обычно это до 1 рабочего дня. Если понадобятся документы — попросим здесь.', action: { label: 'Статус', to }, weight: 70 };
    default:
      return null;
  }
}
