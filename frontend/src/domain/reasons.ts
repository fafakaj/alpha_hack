// Почему действие сейчас недоступно (J5): одна фраза, что сделать. null — доступно.
// Правила доступа проверяет сервер; здесь — подсказки к полям формы, которые клиент ещё не заполнил.
import type { PledgeDraft } from '../components/CollateralFields';

export function pledgeReason(needed: boolean, pledge: PledgeDraft): string | null {
  if (!needed) return null;
  if (!pledge.type) return 'Выберите вид залога';
  if (!pledge.value) return 'Заполните оценку залога';
  return null;
}

/** Сколько согласий осталось отметить — словами */
export function consentsReason(checked: boolean[]): string | null {
  const left = checked.filter((c) => !c).length;
  if (left === 0) return null;
  if (left === 1) return 'Отметьте ещё одно согласие';
  return left === checked.length ? `Отметьте ${left === 3 ? 'три согласия' : `согласия: ${left}`}` : `Отметьте ещё ${left} согласия`;
}

export function innReason(inn: string): string | null {
  if (inn.length >= 10) return null;
  return inn.length === 0 ? 'Введите ИНН' : `ИНН — 10 или 12 цифр, введено ${inn.length}`;
}

export const requiredText = (value: string, reason: string): string | null => (value.trim() ? null : reason);
