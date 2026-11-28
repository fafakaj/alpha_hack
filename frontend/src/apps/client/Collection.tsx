import { Link, useNavigate, useParams } from 'react-router-dom';
import { request, requestBlob } from '../../shared/api/client';
import { usePersona } from '../../shared/state/usePersona';
import { CommandForm, DossierDetails, DossierList, useDossierRead, type Dossier } from '../../shared/ui/CollectionDossier';
import { useInbox } from '../../shared/ui/Notifications';

interface Mandate { id: string; agentName: string; status: string; rights: string[] }
const loadList = (path: string) => request<Dossier[]>('GET', path);
const loadOne = (path: string) => request<Dossier>('GET', path);
const post = (path: string, body: unknown, key: string) => request<Dossier>('POST', path, body, { 'Idempotency-Key': key });

function ClientList({ base }: { base: string }) {
  const list = useDossierRead(base, loadList);
  const mandates = useInbox<Mandate[]>(base.replace(/\/collection$/, '/mandates'));
  const eligible = mandates.data?.filter(m => m.status === 'ACTIVE' && m.rights.includes('VIEW_APPLICATIONS') && m.rights.includes('PREPARE_APPLICATIONS'));
  const navigate = useNavigate();
  return <>
    <section className="card"><h2>Мои досье</h2>
      {list.error && <p role="alert">{list.error} <button onClick={list.refresh}>Обновить</button></p>}
      {list.data && <DossierList rows={list.data} base="/app/collection" empty="У вас пока нет досье." />}
    </section>
    <section className="card"><h2>Покупка оборудования</h2><p>В учебном сценарии У-01 помощник сверит счёт с договором и подготовит условия для выбранного агента.</p>
      {mandates.error && <p role="alert">{mandates.error}</p>}
      {eligible?.length === 0 && <p>Для начала сбора нужен агент с правами просмотра и подготовки заявки. <Link to="/app/agents">Проверить доступы</Link></p>}
      {eligible && eligible.length > 0 && <CommandForm label="Начать сбор" refresh={list.refresh} submit={async (data, key) => {
        const row = await post(base, { mandateId: data.get('mandateId') }, key);
        navigate('/app/collection/' + row.id);
      }}><label>Агент<select name="mandateId" required>{eligible.map(m => <option key={m.id} value={m.id}>{m.agentName}</option>)}</select></label></CommandForm>}
    </section>
  </>;
}

function ClientDossier({ path }: { path: string }) {
  const { data, error, refresh } = useDossierRead(path, loadOne);
  if (error) return <p role="alert">{error} <button onClick={refresh}>Обновить</button></p>;
  if (!data) return <p role="status">Загружаем досье…</p>;
  const editable = data.status !== 'accepted';
  return <div key={data.id} className="collection-sections">
    <DossierDetails row={data} download={id => requestBlob(path + '/sources/' + encodeURIComponent(id))} />
    {editable && <section className="card"><h2>Сообщение и документы</h2>
      <CommandForm key={'message-' + data.version} label="Отправить помощнику" refresh={refresh} submit={async (fields, key) => {
        for (const [name, val] of Array.from(fields)) {
          if ((typeof val === 'string' && val === '') || (val instanceof File && !val.name)) fields.delete(name);
        }
        fields.set('version', String(data.version));
        const body = fields.has('file') ? fields : new URLSearchParams(
          Array.from(fields, ([name, value]) => [name, String(value)] as [string, string]));
        await post(path + '/messages', body, key);
      }}>
        <label>Сообщение<textarea name="text" rows={3} maxLength={4000} /></label>
        <label>Документ по сделке<input name="file" type="file" accept=".pdf,.jpg,.jpeg,.png,.csv,.txt" /></label>
        <details><summary>Указать условия отдельными полями</summary>
          <label>Сумма кредита, ₽<input name="requestedAmount" type="number" min="0.01" step="0.01" /></label>
          <label>Срок, мес.<input name="termMonths" type="number" min="1" step="1" /></label>
          <label>Добавлю собственными средствами, ₽<input name="contributionAmount" type="number" min="0" step="0.01" /></label>
          <label>Когда пришлю договор<input name="promiseContractOn" type="date" /></label>
          <label><input name="allowExternalTerm" type="checkbox" value="true" /> Разрешаю отправить синтетическую фразу о сроке внешней модели для этого сообщения.</label>
        </details>
      </CommandForm>
    </section>}
    {editable && data.documents.length > 0 && <details className="card"><summary>Исключить документ из текущей редакции</summary>
      {data.documents.map(doc => <CommandForm key={doc.sourceId + data.version} label={'Исключить ' + doc.name} refresh={refresh}
        submit={async (_fields, key) => { await post(path + '/sources/' + encodeURIComponent(doc.sourceId) + '/remove', { version: data.version }, key); }} />)}
    </details>}
    {data.status === 'awaitingConfirmation' && <section className="card"><h2>Подтверждение условий</h2>
      <CommandForm key={'confirm-' + data.version} label="Подтвердить и передать агенту" refresh={refresh} submit={async (_fields, key) => {
        await post(path + '/confirm', { version: data.version, shareWithAgent: true }, key);
      }}><label><input type="checkbox" required /> Подтверждаю условия редакции {data.version} и разрешаю передать досье выбранному агенту.</label></CommandForm>
    </section>}
    {(data.shared ?? data.status === 'queued') && <CommandForm key={'withdraw-' + data.version} label="Отозвать согласие на передачу" refresh={refresh} submit={async (_fields, key) => {
      await post(path + '/withdraw', { version: data.version }, key);
    }} />}
  </div>;
}

export default function Collection() {
  const { persona } = usePersona();
  const { id } = useParams();
  const base = '/companies/' + encodeURIComponent(persona.company.inn) + '/collection';
  return <main className="page collection-sections"><header>
    <Link to={id ? '/app/collection' : '/app/applications'}>{id ? 'К списку досье' : 'К заявкам'}</Link>
    <h1>{id ? 'Досье на покупку оборудования' : 'Подготовка досье'}</h1>
  </header>
    {id ? <ClientDossier key={base + id} path={base + '/' + encodeURIComponent(id)} /> : <ClientList key={base} base={base} />}
  </main>;
}
