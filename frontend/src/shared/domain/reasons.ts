// Почему действие сейчас недоступно (J5): одна фраза, что сделать. null — доступно.
// Правила доступа проверяет сервер; здесь — подсказки к полям формы, которые клиент ещё не заполнил.
import type { PledgeDraft } from '../ui/CollateralFields';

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
  if (!inn) return 'Введите ИНН';
  if (!/^\d+$/.test(inn)) return 'ИНН содержит только цифры';
  if (inn.length !== 10 && inn.length !== 12) return `ИНН — 10 или 12 цифр, введено ${inn.length}`;
  const digit = (weights: number[]) => weights.reduce((sum, w, i) => sum + w * Number(inn[i]), 0) % 11 % 10;
  const valid = inn.length === 10
    ? digit([2, 4, 10, 3, 5, 9, 4, 6, 8]) === Number(inn[9])
    : digit([7, 2, 4, 10, 3, 5, 9, 4, 6, 8]) === Number(inn[10]) && digit([3, 7, 2, 4, 10, 3, 5, 9, 4, 6, 8]) === Number(inn[11]);
  return valid ? null : 'Проверьте контрольную сумму ИНН';
}

export const requiredText = (value: string, reason: string): string | null => (value.trim() ? null : reason);
