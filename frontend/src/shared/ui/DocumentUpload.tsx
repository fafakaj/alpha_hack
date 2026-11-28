import { useId, useRef, useState } from 'react';

/**
 * Какие файлы принимает плашка — как DocumentPolicy на сервере.
 * statement — выписка 1С или CSV; scan — документы к траншу (договор, счёт, акт); any — документы по запросу банка.
 */
export type DocumentFormat = 'any' | 'statement' | 'scan';

/** Лимит — как DocumentPolicy.MaxSizeBytes; nginx и Kestrel пропускают тело до 6 МБ */
export const MAX_DOCUMENT_BYTES = 5 * 1024 * 1024;

const EXTENSIONS: Record<DocumentFormat, string[]> = {
  statement: ['txt', 'csv'],
  scan: ['pdf', 'jpg', 'jpeg', 'png'],
  any: ['pdf', 'jpg', 'jpeg', 'png', 'csv', 'txt'],
};

const HINT: Record<DocumentFormat, string> = {
  statement: 'Выписка 1С (.txt) или CSV',
  scan: 'PDF, JPG или PNG',
  any: 'PDF, JPG, PNG, CSV или TXT',
};

/** Сигнатуры двоичных форматов: файл с чужим расширением отсекаем до загрузки */
const SIGNATURES: Record<string, { bytes: number[]; name: string }> = {
  pdf: { bytes: [0x25, 0x50, 0x44, 0x46, 0x2d], name: 'PDF' },
  jpg: { bytes: [0xff, 0xd8, 0xff], name: 'JPG' },
  jpeg: { bytes: [0xff, 0xd8, 0xff], name: 'JPG' },
  png: { bytes: [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a], name: 'PNG' },
};

export const documentAccept = (format: DocumentFormat) => EXTENSIONS[format].map((e) => '.' + e).join(',');
export const documentHint = (format: DocumentFormat) => `${HINT[format]}, до 5 МБ.`;

const extensionOf = (name: string) => /\.([^.]+)$/.exec(name)?.[1]?.toLowerCase() ?? '';

/** Быстрая проверка без чтения файла: пустой, больше лимита, формат не из списка */
export function documentProblem(file: Pick<File, 'name' | 'size'>, format: DocumentFormat = 'any') {
  if (!file.size) return 'Файл пустой. Выберите другой файл.';
  if (file.size > MAX_DOCUMENT_BYTES) return `Файл больше 5 МБ (${(file.size / 1024 / 1024).toFixed(1).replace('.', ',')} МБ). Сожмите скан или выберите другой файл.`;
  if (!EXTENSIONS[format].includes(extensionOf(file.name))) return `Неподходящий формат. Нужен ${HINT[format]}.`;
  return '';
}

function readHead(file: Blob, size: number): Promise<Uint8Array> {
  const head = file.slice(0, size);
  if (typeof head.arrayBuffer === 'function') return head.arrayBuffer().then((b) => new Uint8Array(b));
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(new Uint8Array(reader.result as ArrayBuffer));
    reader.onerror = () => reject(reader.error);
    reader.readAsArrayBuffer(head);
  });
}

/** Полная проверка: ещё и содержимое соответствует расширению (PDF начинается с %PDF-, в тексте нет двоичных данных) */
export async function checkDocument(file: File, format: DocumentFormat = 'any'): Promise<string> {
  const quick = documentProblem(file, format);
  if (quick) return quick;
  const ext = extensionOf(file.name);
  let head: Uint8Array;
  try {
    head = await readHead(file, 4096);
  } catch {
    return 'Не удалось прочитать файл. Выберите его ещё раз.';
  }
  const signature = SIGNATURES[ext];
  if (signature) {
    return signature.bytes.every((b, i) => head[i] === b) ? '' : `Содержимое файла не похоже на ${signature.name}: проверьте, что расширение не переименовано.`;
  }
  return head.includes(0) ? 'Текстовый файл содержит двоичные данные. Выгрузите выписку заново в формате 1С или CSV.' : '';
}

export function DocumentUpload({ statement = false, onUpload }: { statement?: boolean; onUpload(file: File): Promise<unknown> }) {
  const format: DocumentFormat = statement ? 'statement' : 'any';
  const id = useId();
  const node = useRef<HTMLInputElement>(null);
  const lock = useRef(false);
  const [file, setFile] = useState<File>();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [result, setResult] = useState('');
  const [problem, setProblem] = useState('');
  const [checking, setChecking] = useState(false);
  async function send() {
    if (!file || problem || checking || lock.current) return;
    lock.current = true;
    setBusy(true);
    setError('');
    setResult('');
    try {
      await onUpload(file);
      setResult(`Файл «${file.name}» сохранён`);
      setFile(undefined);
      if (node.current) node.current.value = '';
    } catch (e) {
      setError((e as Error).message || 'Не удалось загрузить файл. Повторите попытку.');
    } finally {
      lock.current = false;
      setBusy(false);
    }
  }
  // Поле выбора файла скрыто визуально, но остаётся в порядке Tab: его подпись выглядит как кнопка, как было в кабинете
  return <div className="doc-upload">
    <div className="doc-upload-row">
      <input id={id} ref={node} type="file" className="doc-upload-input" disabled={busy} aria-invalid={!!problem} aria-describedby={id + '-help ' + id + '-error'}
        accept={documentAccept(format)} onChange={e => {
          const picked = e.target.files?.[0];
          setFile(picked); setResult(''); setError('');
          setProblem(picked ? documentProblem(picked, format) : '');
          if (!picked) return;
          // Содержимое читаем асинхронно; если за это время выбрали другой файл — ответ устарел
          setChecking(true);
          void checkDocument(picked, format).then(p => {
            if (node.current?.files?.[0] !== picked) return;
            setProblem(p);
            setChecking(false);
          });
        }} />
      <label htmlFor={id} className="btn-soft doc-upload-pick">
        <svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
          <path d="m21 11-8.5 8.5a5 5 0 0 1-7-7L14 4a3.3 3.3 0 0 1 4.7 4.7L10.2 17.2a1.7 1.7 0 0 1-2.4-2.4L15.5 7" />
        </svg>
        Выбрать файл
      </label>
      {file && <span className="doc-upload-name" title={file.name}>{file.name}</span>}
      {file && !problem && (
        <button type="button" className="btn-main primary" disabled={busy || checking} aria-busy={busy} onClick={() => void send()}>
          {busy ? 'Загружаем…' : error ? 'Повторить загрузку' : 'Загрузить'}
        </button>
      )}
    </div>
    <p id={id + '-help'} className="small muted doc-upload-help">{documentHint(format)}</p>
    <p id={id + '-error'} role="alert" className="small doc-problem">{error || problem}</p>
    <span role="status" className="small doc-upload-done">{result}</span>
  </div>;
}
