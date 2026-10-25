import type { DemoCompany } from './types';

// Сюжеты демо-компаний для лендинга и онбординга. Реестр, счёт, кредитная история и прогноз — только в API (mock-external),
// здесь лишь подписи и типичный запрос для кнопки «попробовать». ИНН синтетические, с корректной контрольной суммой.
export const DEMO_COMPANIES: DemoCompany[] = [
  {
    id: 'coffee',
    inn: '165552601875',
    shortName: 'Кофейня «Зерно»',
    story: 'ИП, 3 года, стабильная выручка. В ноябре сезонный спад, а зарплата и налоги по графику — радар видит кассовый разрыв.',
    user: { name: 'Анна Смирнова', role: 'Владелица' },
    demoRequest: { productId: 'overdraft', amount: 500_000, termMonths: 12, purpose: 'Кассовый разрыв' },
  },
  {
    id: 'logistics',
    inn: '6316159084',
    shortName: 'ООО «ВолгаТрансЛогистик»',
    story: 'Перевозчик, 5 лет. Хочет 25 млн на новые тягачи, но долговая нагрузка уже заметная — банк предложит меньшую сумму или больший срок и подскажет про лизинг.',
    user: { name: 'Игорь Белов', role: 'Генеральный директор' },
    demoRequest: { productId: 'growth', amount: 25_000_000, termMonths: 36, purpose: 'Покупка транспорта' },
  },
  {
    id: 'construction',
    inn: '7704301663',
    shortName: 'ООО «СтройМонолит»',
    story: 'Компании полгода. Для кредитов без залога нужен срок бизнеса от 9–12 месяцев — будет отказ по стоп-фактору и план, когда вернуться.',
    user: { name: 'Дмитрий Орлов', role: 'Учредитель' },
    demoRequest: { productId: 'express', amount: 3_000_000, termMonths: 24, purpose: 'Оборудование' },
  },
  {
    id: 'retail',
    inn: '667013186014',
    shortName: 'ИП Ковалёв «Дом и сад»',
    story: 'Магазин товаров для дачи, 2 года, счёт в другом банке, кредитной истории нет. Банк попросит выписку в формате 1С — после разбора оборотов будет одобрение.',
    user: { name: 'Сергей Ковалёв', role: 'Владелец' },
    demoRequest: { productId: 'express', amount: 1_000_000, termMonths: 24, purpose: 'Закупка товара' },
  },
  {
    id: 'factory',
    inn: '5260913900',
    shortName: 'ООО «ТехПрофиль»',
    story: 'Производство металлопрофиля, 7 лет. Просит 60 млн под залог цеха (оценка 95 млн) на модернизацию — такие сделки всегда смотрит андеррайтер.',
    user: { name: 'Марина Ларина', role: 'Финансовый директор' },
    demoRequest: { productId: 'secured', amount: 60_000_000, termMonths: 84, purpose: 'Модернизация производства', collateral: true, collateralValue: 95_000_000 },
  },
];

export const demoByInn = (inn: string): DemoCompany | undefined => DEMO_COMPANIES.find((d) => d.inn === inn);

/** Типичный запрос для компании: из сюжета демо или разумные значения для «своего» ИНН */
export function defaultRequest(inn: string): DemoCompany['demoRequest'] {
  return demoByInn(inn)?.demoRequest ?? { productId: 'express', amount: 1_000_000, termMonths: 24, purpose: 'Оборудование' };
}
