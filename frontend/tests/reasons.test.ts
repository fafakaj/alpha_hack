// Пометка жюри J5: у недоступного действия есть причина
import { readFileSync, readdirSync } from 'node:fs';
import { join } from 'node:path';
import { describe, expect, it } from 'vitest';
import { consentsReason, innReason, pledgeReason, requiredText } from '../src/domain/reasons';

describe('J5: причины', () => {
  it('залог', () => {
    expect(pledgeReason(false, {})).toBeNull();
    expect(pledgeReason(true, {})).toBe('Выберите вид залога');
    expect(pledgeReason(true, { type: 'EQUIPMENT' })).toBe('Заполните оценку залога');
    expect(pledgeReason(true, { type: 'EQUIPMENT', value: 1 })).toBeNull();
  });
  it('согласия', () => {
    expect(consentsReason([false, false, false])).toBe('Отметьте три согласия');
    expect(consentsReason([true, false, false])).toBe('Отметьте ещё 2 согласия');
    expect(consentsReason([true, true, false])).toBe('Отметьте ещё одно согласие');
    expect(consentsReason([true, true, true])).toBeNull();
  });
  it('ИНН и обязательный текст', () => {
    expect(innReason('')).toBe('Введите ИНН');
    expect(innReason('77047')).toBe('ИНН — 10 или 12 цифр, введено 5');
    expect(innReason('7704777777')).toBeNull();
    expect(requiredText('  ', 'x')).toBe('x');
    expect(requiredText('да', 'x')).toBeNull();
  });
});

describe('J5-R2: причины не прячем в title', () => {
  it('ни одна кнопка не объясняет недоступность через title', () => {
    const files = readdirSync('src/pages').map((f) => join('src/pages', f)).concat(readdirSync('src/components').map((f) => join('src/components', f)));
    expect(files.filter((f) => /title=\{[^}]*\? undefined/.test(readFileSync(f, 'utf8')))).toEqual([]);
  });
});
