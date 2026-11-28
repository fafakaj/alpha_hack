import { useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { formatRub } from '../../shared/domain/money';
import { appUrl, call, type Application } from './api';

interface Proposal {
  modelVersion?: string;
  id: string;
  product: string;
  amount: number;
  termMonths: number;
  purpose: string;
  explanation: string;
}
export function ProposalForm({ inn, refresh }: { inn: string; refresh(): void }) {
  const [text, setText] = useState('');
  const [proposal, setProposal] = useState<Proposal>();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const navigate = useNavigate();
  const path = `/clients/${encodeURIComponent(inn)}/proposals`;
  async function run(action: 'propose' | 'confirm' | 'reject') {
    if (busy) return;
    setBusy(true);
    setError('');
    try {
      if (action === 'reject' && proposal) {
        await call<Proposal>(`${path}/${encodeURIComponent(proposal.id)}/reject`, 'POST');
        setProposal(undefined);
        refresh();
      } else if (action === 'confirm' && proposal) {
        const draft = await call<Application>(`${path}/${encodeURIComponent(proposal.id)}/confirm`, 'POST');
        refresh();
        navigate(appUrl(draft), { replace: true });
      } else setProposal(await call<Proposal>(path, 'POST', { text: text.trim() }));
    } catch (e) {
      setError((e as Error).message);
    } finally {
      setBusy(false);
    }
  }
  return (
    <section className="card">
      <h2>Подготовить условия с ассистентом</h2>
      <form
        onSubmit={(e) => {
          e.preventDefault();
          void run('propose');
        }}
      >
        <label>
          Что нужно клиенту
          <textarea
            required
            maxLength={500}
            value={text}
            disabled={busy}
            onChange={(e) => {
              setText(e.target.value);
              setProposal(undefined);
            }}
            placeholder="Нужно 2 млн рублей на оборудование на 24 месяца"
          />
        </label>
        <button disabled={busy || !text.trim()}>Предложить условия</button>
      </form>
      {proposal && (
        <div aria-live="polite">
          <h3>Предложение ассистента</h3>
          <p>
            {proposal.purpose} · {proposal.product} · {formatRub(proposal.amount)} · {proposal.termMonths} мес.
          </p>
          <p>{proposal.explanation}</p>
          <small>{!proposal.modelVersion || proposal.modelVersion === 'rules' ? 'Подбор по правилам банка' : `Разбор запроса моделью ${proposal.modelVersion}. Условия рассчитаны банком.`}</small>
          <button disabled={busy} onClick={() => void run('confirm')}>
            Подтвердить и создать черновик
          </button>
          <button disabled={busy} className="subtle" onClick={() => void run('reject')}>
            Отклонить предложение
          </button>
        </div>
      )}
      {error && <p role="alert">{error}</p>}
    </section>
  );
}
