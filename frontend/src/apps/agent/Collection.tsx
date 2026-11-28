import { Link, useNavigate, useParams } from 'react-router-dom';
import { CommandForm, DossierDetails, DossierList, useDossierRead, type Dossier } from '../../shared/ui/CollectionDossier';
import { call, getToken } from './api';

const readList = (path: string) => call<Dossier[]>(path);
const readOne = (path: string) => call<Dossier>(path);
function Queue() {
  const { data, error, refresh } = useDossierRead('/collection', readList);
  return <section className="card">{error ? <p role="alert">{error} <button onClick={refresh}>Обновить</button></p>
    : data ? <DossierList rows={data} base="/agent/collections" empty="Досье на проверку пока нет." />
      : <p role="status">Загружаем очередь…</p>}</section>;
}
function Review({ path }: { path: string }) {
  const navigate = useNavigate();
  const { data, error, refresh } = useDossierRead(path, readOne);
  if (error) return <p role="alert">{error} <button onClick={refresh}>Обновить</button></p>;
  if (!data) return <p role="status">Загружаем досье…</p>;
  async function download(id: string) {
    const response = await fetch('/api/v1/agent' + path + '/sources/' + encodeURIComponent(id), {
      headers: { Authorization: 'Bearer ' + getToken() },
    });
    if (!response.ok) { refresh(); throw new Error('Документ недоступен. Обновите досье.'); }
    return response.blob();
  }
  const decide = async (decision: string, key: string, question?: string, field?: string) => {
    await call(path + '/decisions', 'POST', { version: data.version, decision, question, field }, { 'Idempotency-Key': key });
    navigate('/agent/collections');
  };
  return <><DossierDetails row={data} download={download} />
    {data.status === 'queued' && <section className="card" key={data.version}><h2>Решение по редакции {data.version}</h2>
      <CommandForm label="Подтвердить комплект" refresh={refresh} submit={async (_fields, key) => decide('accept', key)} />
      <CommandForm label="Вернуть с вопросом" refresh={refresh} submit={async (fields, key) => decide('return', key, String(fields.get('question')).trim(), String(fields.get('field')))}>
        <label>Что уточнить<select name="field" required defaultValue="">
          <option value="" disabled>Выберите пункт</option>
          <option value="termMonths">Срок кредита</option><option value="requestedAmount">Сумма кредита</option>
          <option value="contributionAmount">Собственные средства</option><option value="invoice">Счёт</option><option value="contract">Договор</option>
        </select></label>
        <label>Вопрос клиенту<textarea name="question" rows={2} required maxLength={400} /></label>
      </CommandForm>
    </section>}
  </>;
}
export default function Collection() {
  const { id } = useParams();
  return <div className="collection-sections"><header>
    <Link to={id ? '/agent/collections' : '/agent/'}>{id ? 'К очереди досье' : 'К задачам'}</Link>
    <h1>{id ? 'Проверка досье' : 'Досье на проверку'}</h1>
  </header>{id ? <Review key={id} path={'/collection/' + encodeURIComponent(id)} /> : <Queue />}</div>;
}
