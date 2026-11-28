import { useId, useRef, useState } from 'react';

export function documentProblem(file: Pick<File, 'name' | 'size'>, statement: boolean) {
  if (!file.size) return 'Файл пустой. Выберите другой файл.';
  if (file.size > 5 * 1024 * 1024) return 'Файл больше 5 МБ.';
  const formats = statement ? /\.(csv|txt)$/i : /\.(pdf|jpe?g|png|csv|txt)$/i;
  return formats.test(file.name) ? '' : 'Проверьте формат файла.';
}

export function DocumentUpload({ statement = false, onUpload }: { statement?: boolean; onUpload(file: File): Promise<unknown> }) {
  const id = useId();
  const node = useRef<HTMLInputElement>(null);
  const lock = useRef(false);
  const [file, setFile] = useState<File>();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [result, setResult] = useState('');
  const problem = file ? documentProblem(file, statement) : '';
  async function send() {
    if (!file || problem || lock.current) return;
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
  return <div>
    <label htmlFor={id}>Выбрать файл</label>
    <p id={id + '-help'}>{statement ? 'Выписка 1С (.txt) или CSV' : 'PDF, JPG, PNG, CSV или TXT'}. До 5 МБ.</p>
    <input id={id} ref={node} type="file" disabled={busy} aria-invalid={!!problem} aria-describedby={id + '-help ' + id + '-error'}
      accept={statement ? '.txt,.csv' : '.pdf,.jpg,.jpeg,.png,.csv,.txt'} onChange={e => {
        setFile(e.target.files?.[0]); setResult(''); setError('');
      }} />
    <p id={id + '-error'} role="alert">{error || problem}</p>
    <button type="button" disabled={!file || !!problem || busy} onClick={() => void send()}>
      {busy ? 'Загружаем…' : error ? 'Повторить загрузку' : 'Загрузить'}
    </button>
    <span role="status">{result}</span>
  </div>;
}
