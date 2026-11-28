import type { Persona } from './types';

// Демо-персоны: кто входит в кабинет, сюжет и карточка компании для автозаполнения. Счёт, БКИ и флаги рисков —
// только в seed/personas.json на сервере: прогноз, решения и снимок источников фронт берёт из API.
// Все данные синтетические. ИНН сгенерированы с корректной контрольной суммой, реальным компаниям не принадлежат.
export const PERSONAS: Persona[] = [
  {
    id: 'coffee',
    shortName: 'Кофейня «Зерно»',
    story: 'ИП, 3 года, стабильная выручка. В ноябре сезонный спад, а зарплата и налоги по графику — радар видит кассовый разрыв.',
    user: { name: 'Анна Смирнова', role: 'Владелица' },
    company: {
      inn: '165552601875',
      ogrn: '323169000123456',
      name: 'ИП Смирнова Анна Викторовна',
      form: 'ИП',
      okved: '56.10 Деятельность ресторанов и кафе',
      industry: 'horeca',
      region: 'Казань',
      registeredAt: '2023-09-12',
      director: 'Смирнова А. В.',
      revenueLastYear: 22_400_000,
      revenuePrevYear: 18_900_000,
      employees: 14,
    },
    hasStatements: true,
    demoRequest: { productId: 'overdraft', amount: 500_000, termMonths: 12, purpose: 'Кассовый разрыв' },
  },
  {
    id: 'logistics',
    shortName: 'ООО «ВолгаТрансЛогистик»',
    story: 'Перевозчик, 5 лет. Хочет 25 млн на новые тягачи, но долговая нагрузка уже заметная — банк предложит меньшую сумму или больший срок.',
    user: { name: 'Игорь Белов', role: 'Генеральный директор' },
    company: {
      inn: '6316159084',
      ogrn: '1216300012345',
      name: 'ООО «ВолгаТрансЛогистик»',
      form: 'ООО',
      okved: '49.41 Деятельность автомобильного грузового транспорта',
      industry: 'logistics',
      region: 'Самара',
      registeredAt: '2021-04-02',
      director: 'Белов И. С.',
      revenueLastYear: 74_000_000,
      revenuePrevYear: 69_500_000,
      employees: 38,
    },
    hasStatements: true,
    demoRequest: { productId: 'growth', amount: 25_000_000, termMonths: 36, purpose: 'Покупка транспорта' },
  },
  {
    id: 'construction',
    shortName: 'ООО «СтройМонолит»',
    story: 'Компании полгода. Для кредитов без залога нужен срок бизнеса от 9–12 месяцев — будет отказ по стоп-фактору и план, когда вернуться.',
    user: { name: 'Дмитрий Орлов', role: 'Учредитель' },
    company: {
      inn: '7704301663',
      ogrn: '1267700054321',
      name: 'ООО «СтройМонолит»',
      form: 'ООО',
      okved: '41.20 Строительство жилых и нежилых зданий',
      industry: 'construction',
      region: 'Москва',
      registeredAt: '2026-05-01',
      director: 'Орлов Д. А.',
      revenueLastYear: 0,
      revenuePrevYear: 0,
      employees: 9,
    },
    hasStatements: true,
    demoRequest: { productId: 'express', amount: 3_000_000, termMonths: 24, purpose: 'Оборудование' },
  },
  {
    id: 'retail',
    shortName: 'ИП Ковалёв «Дом и сад»',
    story: 'Магазин товаров для дачи, 2 года, обслуживается в другом банке. Банку не хватает выписки — заявка уйдёт в «Нужна информация», после загрузки будет одобрение.',
    user: { name: 'Сергей Ковалёв', role: 'Владелец' },
    company: {
      inn: '667013186014',
      ogrn: '324665800098765',
      name: 'ИП Ковалёв Сергей Петрович',
      form: 'ИП',
      okved: '47.52 Торговля розничная скобяными изделиями и садовым инвентарём',
      industry: 'retail',
      region: 'Екатеринбург',
      registeredAt: '2024-05-20',
      director: 'Ковалёв С. П.',
      revenueLastYear: 15_600_000,
      revenuePrevYear: 11_200_000,
      employees: 6,
    },
    hasStatements: false,
    demoRequest: { productId: 'express', amount: 1_000_000, termMonths: 24, purpose: 'Закупка товара' },
  },
  {
    id: 'factory',
    shortName: 'ООО «ТехПрофиль»',
    story: 'Производство металлопрофиля, 7 лет. Просит 55 млн под залог цеха на модернизацию — такие сделки всегда смотрит андеррайтер.',
    user: { name: 'Марина Ларина', role: 'Финансовый директор' },
    company: {
      inn: '5260913900',
      ogrn: '1195275011223',
      name: 'ООО «ТехПрофиль»',
      form: 'ООО',
      okved: '25.11 Производство строительных металлических конструкций',
      industry: 'manufacturing',
      region: 'Нижний Новгород',
      registeredAt: '2019-03-14',
      director: 'Гусев П. Н.',
      revenueLastYear: 182_000_000,
      revenuePrevYear: 171_000_000,
      employees: 120,
    },
    hasStatements: true,
    demoRequest: { productId: 'secured', amount: 55_000_000, termMonths: 120, purpose: 'Модернизация производства', collateral: true, pledge: { type: 'REAL_ESTATE', value: 95_000_000 } },
  },
];

const companyProfiles = new Map<string, Persona>();

export function companyPersona(inn: string): Persona {
  const form = inn.length === 12 ? 'ИП' : 'ООО';
  const name = `${form}, ИНН ${inn}`;
  return {
    id: 'company-' + inn, shortName: name, story: '', user: {name: 'Представитель компании', role: 'Владелец'},
    company: {inn, name, form, ogrn: '', okved: '', industry: 'retail', region: '', registeredAt: '', director: '',
      employees: 0, revenueLastYear: 0, revenuePrevYear: 0},
    hasStatements: false, demoRequest: {productId: 'express', amount: 500000, termMonths: 12, purpose: 'Пополнение оборотных средств'},
  };
}

export function rememberCompany(persona: Persona) {
  companyProfiles.set(persona.id, persona);
  try { sessionStorage.setItem('alfa-profile-' + persona.id, JSON.stringify(persona)); } catch { /* вкладка без хранилища */ }
}

export function personaById(id: string): Persona {
  if (/^(?:\d{10}|\d{12})$/.test(id)) return personaById('company-' + id);
  if (/^company-(?:\d{10}|\d{12})$/.test(id)) {
    const cached = companyProfiles.get(id);
    if (cached) return cached;
    try {
      const stored = JSON.parse(sessionStorage.getItem('alfa-profile-' + id) ?? 'null') as Persona | null;
      if (stored?.id === id && stored.company.inn === id.slice(8)) return stored;
    } catch { /* профиль будет обновлён после входа */ }
    return companyPersona(id.slice(8));
  }
  return PERSONAS.find((p) => p.id === id) ?? PERSONAS[0];
}
