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
  // Поле выбора файла скрыто визуально, но остаётся в порядке Tab: его подпись выглядит как кнопка, как было в кабинете
  return <div className="doc-upload">
    <div className="doc-upload-row">
      <input id={id} ref={node} type="file" className="doc-upload-input" disabled={busy} aria-invalid={!!problem} aria-describedby={id + '-help ' + id + '-error'}
        accept={statement ? '.txt,.csv' : '.pdf,.jpg,.jpeg,.png,.csv,.txt'} onChange={e => {
          setFile(e.target.files?.[0]); setResult(''); setError('');
        }} />
      <label htmlFor={id} className="btn-soft doc-upload-pick">
        <svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
          <path d="m21 11-8.5 8.5a5 5 0 0 1-7-7L14 4a3.3 3.3 0 0 1 4.7 4.7L10.2 17.2a1.7 1.7 0 0 1-2.4-2.4L15.5 7" />
        </svg>
        Выбрать файл
      </label>
      {file && <span className="doc-upload-name" title={file.name}>{file.name}</span>}
      {file && !problem && (
        <button type="button" className="btn-main primary" disabled={busy} aria-busy={busy} onClick={() => void send()}>
          {busy ? 'Загружаем…' : error ? 'Повторить загрузку' : 'Загрузить'}
        </button>
      )}
    </div>
    <p id={id + '-help'} className="small muted doc-upload-help">{statement ? 'Выписка 1С (.txt) или CSV' : 'PDF, JPG, PNG, CSV или TXT'}, до 5 МБ.</p>
    <p id={id + '-error'} role="alert" className="small doc-problem">{error || problem}</p>
    <span role="status" className="small doc-upload-done">{result}</span>
  </div>;
}
