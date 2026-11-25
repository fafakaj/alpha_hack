// Каталог продуктов — с сервера (GET /products): параметры и кредитная политика живут в одном месте,
// в ProductCatalog бэкенда. Копии во фронте нет: кабинет и бэк-офис ждут каталог перед первым экраном.
import { useEffect, useState } from 'react';
import { request } from '../api/client';
import { sessionCached } from '../api/sessionCache';
import type { CreditProduct, ProductId } from './types';

interface ProductDto extends Omit<CreditProduct, 'id' | 'collateral'> {
  code: string;
  collateral: 'NONE' | 'OPTIONAL' | 'REQUIRED';
}

let catalog: CreditProduct[] = [];
let loading: Promise<CreditProduct[]> | null = null;

function toProduct(p: ProductDto): CreditProduct {
  const { code, collateral, ...rest } = p;
  return { ...rest, id: code.toLowerCase() as ProductId, collateral: collateral.toLowerCase() as CreditProduct['collateral'] };
}

/** Загружает каталог один раз (перезагрузка страницы берёт его из кэша сессии); при ошибке следующий вызов попробует снова */
export function loadProducts(): Promise<CreditProduct[]> {
  loading ??= sessionCached('products', () =>
    request<ProductDto[]>('GET', window.location.pathname.startsWith('/backoffice') ? '/backoffice/products' : '/products'),
  )
    .then((list) => (catalog = list.map(toProduct)))
    .catch((e: unknown) => {
      loading = null;
      throw e;
    });
  return loading;
}

/** Каталог загружен: можно рисовать экраны с продуктами. error — сервер недоступен, retry — попробовать снова */
export function useProducts(): { ready: boolean; error: boolean; retry(): void } {
  const [state, setState] = useState<'loading' | 'ready' | 'error'>(catalog.length ? 'ready' : 'loading');
  const [attempt, setAttempt] = useState(0);
  useEffect(() => {
    if (catalog.length) return;
    let alive = true;
    loadProducts()
      .then(() => alive && setState('ready'))
      .catch(() => alive && setState('error'));
    return () => {
      alive = false;
    };
  }, [attempt]);
  return {
    ready: state === 'ready',
    error: state === 'error',
    retry: () => {
      setState('loading');
      setAttempt((n) => n + 1);
    },
  };
}

export function allProducts(): CreditProduct[] {
  return catalog;
}

export function productById(id: ProductId): CreditProduct {
  const product = catalog.find((p) => p.id === id);
  if (!product) throw new Error(`Unknown product ${id}`);
  return product;
}
