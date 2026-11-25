// Ответы, которые почти не меняются (каталог продуктов, статус ассистента): один запрос на сессию вкладки,
// повтор — не чаще раза в минуту. Каждая перезагрузка страницы иначе запрашивала бы их заново,
// а лимит чтений на сервере общий на адрес — эксперты жюри приходят с одного.
const TTL_MS = 60_000;
const PREFIX = 'alfa-vovremya-cache:';
const inFlight = new Map<string, Promise<unknown>>();

interface Entry<T> {
  at: number;
  value: T;
}

function read<T>(key: string): Entry<T> | null {
  try {
    return JSON.parse(sessionStorage.getItem(PREFIX + key) ?? 'null') as Entry<T> | null;
  } catch {
    return null; // хранилище недоступно (приватный режим) — просто запрашиваем
  }
}

function write<T>(key: string, value: T) {
  try {
    sessionStorage.setItem(PREFIX + key, JSON.stringify({ at: Date.now(), value } satisfies Entry<T>));
  } catch {
    // без хранилища кэш живёт только в памяти этой страницы — запросы одновременных вызовов всё равно склеены
  }
}

/** Свежий ответ из кэша или один общий запрос на все одновременные вызовы. Ошибка не кэшируется */
export function sessionCached<T>(key: string, load: () => Promise<T>): Promise<T> {
  const saved = read<T>(key);
  if (saved && Date.now() - saved.at < TTL_MS) return Promise.resolve(saved.value);
  let pending = inFlight.get(key) as Promise<T> | undefined;
  if (!pending) {
    pending = load()
      .then((value) => {
        write(key, value);
        return value;
      })
      .finally(() => inFlight.delete(key));
    inFlight.set(key, pending);
  }
  return pending;
}
