import { describe, expect, it } from 'vitest';
import { checkDocument, documentProblem, MAX_DOCUMENT_BYTES } from '../src/shared/ui/DocumentUpload';

const pdf = (name = 'договор.pdf') => new File([new Uint8Array([0x25, 0x50, 0x44, 0x46, 0x2d, 0x31])], name);

describe('Проверка загружаемых документов', () => {
  it('принимает файл, содержимое которого совпадает с расширением', async () => {
    expect(await checkDocument(pdf(), 'scan')).toBe('');
    expect(await checkDocument(new File(['1CClientBankExchange\n'], 'выписка.txt'), 'statement')).toBe('');
  });

  it('отсекает переименованный файл: расширение PDF, внутри картинка', async () => {
    const fake = new File([new Uint8Array([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a])], 'счёт.pdf');
    expect(await checkDocument(fake, 'scan')).toMatch('не похоже на PDF');
  });

  it('не берёт формат не из списка плашки', async () => {
    expect(await checkDocument(pdf(), 'statement')).toMatch('Неподходящий формат');
    expect(await checkDocument(new File(['a;b'], 'выписка.csv'), 'scan')).toMatch('Неподходящий формат');
    expect(documentProblem({ name: 'macro.exe', size: 10 })).toMatch('Неподходящий формат');
    expect(documentProblem({ name: 'без-расширения', size: 10 })).toMatch('Неподходящий формат');
  });

  it('отсекает пустой, слишком большой и двоичный «текстовый» файл', async () => {
    expect(documentProblem({ name: 'a.pdf', size: 0 }, 'scan')).toMatch('пустой');
    expect(documentProblem({ name: 'a.pdf', size: MAX_DOCUMENT_BYTES + 1 }, 'scan')).toMatch('больше 5 МБ');
    expect(documentProblem({ name: 'a.pdf', size: MAX_DOCUMENT_BYTES }, 'scan')).toBe('');
    expect(await checkDocument(new File([new Uint8Array([0x50, 0x4b, 0x03, 0x04, 0x00])], 'выписка.txt'), 'statement')).toMatch('двоичные');
  });
});
