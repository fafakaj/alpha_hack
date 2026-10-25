import { api, toProduct, type PolicyDto } from '../api/client';
import type { CreditProduct, ProductId } from './types';

// Каталог продуктов и кредитная политика — из API (credit-policy.json на бэкенде). Фронт не держит копию порогов:
// загружаем один раз при старте (main.tsx), дальше читаем синхронно.
let products: CreditProduct[] = [];
let policy: Omit<PolicyDto, 'products'> | null = null;

export async function loadCatalog(): Promise<void> {
  const p = await api.policy();
  const { products: list, ...rest } = p;
  products = list.map(toProduct);
  policy = rest;
}

export function allProducts(): CreditProduct[] {
  return products;
}

export function currentPolicy() {
  return policy;
}

export function productById(id: ProductId): CreditProduct {
  const product = products.find((p) => p.id === id);
  if (!product) throw new Error(`Каталог не загружен или нет продукта ${id}`);
  return product;
}
