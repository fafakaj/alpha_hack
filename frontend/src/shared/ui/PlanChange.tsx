import { useState } from 'react';
import { loansApi, type LoanDetailsDto, type PlanChangeDto, type PlanChangeLine, type TrancheDto } from '../api/loans';
import { actionOf, formatDay, formatMoney, planChangeProblem } from '../domain/loans';
import { GatedButton } from '../access/Gated';

export const PLAN_CHANGE_STATUS: Record<PlanChangeDto['status'], string> = {
  REQUESTED: 'на решении у аналитика',
  AWAITING_SIGNATURE: 'банк согласен, ждёт вашей подписи',
  SIGNED: 'подписан, действует',
  DECLINED: 'отклонён',
  CANCELLED: 'отозван',
};

/** Было → станет по каждому невыданному траншу */
export function PlanDiff({ tranches, lines }: { tranches: TrancheDto[]; lines: PlanChangeLine[] }) {
  return (
    <div className="table-scroll" tabIndex={0} role="region" aria-label="Изменения плана">
      <table className="table">
        <thead>
          <tr>
            <th>№</th>
            <th>Было</th>
            <th>Станет</th>
          </tr>
        </thead>
        <tbody>
          {lines.map((l) => {
            const t = tranches.find((x) => x.no === l.no);
            return (
              <tr key={l.no}>
                <td>{l.no}</td>
                <td>{t && `${formatMoney(t.amount)}, ${formatDay(t.plannedOn)}, ${t.purpose}`}</td>
                <td>
                  <b>
                    {formatMoney(l.amount)}, {formatDay(l.plannedOn)}, {l.purpose}
                  </b>
                </td>
              </tr>
            );
          })}
        </tbody>
      </table>
    </div>
  );
}

/** План после подписания: клиент просит, аналитик решает, клиент подписывает заново (J2-R12) */
export function PlanChangePanel({ inn, details, onDone }: { inn: string; details: LoanDetailsDto; onDone: (d: LoanDetailsDto) => void }) {
  const { loan, tranches, drawdownEnd } = details;
  const change = actionOf(details.availableActions, 'CHANGE_PLAN');
  const sign = actionOf(details.availableActions, 'SIGN_PLAN');
  const open = details.planChanges.find((c) => c.status === 'REQUESTED' || c.status === 'AWAITING_SIGNATURE');
  const last = details.planChanges[0];
  const planned = tranches.filter((t) => t.status === 'PLANNED' || t.status === 'NEED_INFO');
  const [lines, setLines] = useState<PlanChangeLine[] | null>(null);
  const [reason, setReason] = useState('');
  const [agreed, setAgreed] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  if (!change) return null;
  const total = planned.reduce((s, t) => s + t.amount, 0);
  const problem = lines && planChangeProblem(lines, total, loan.businessDate, drawdownEnd);
  const set = (no: number, patch: Partial<PlanChangeLine>) => setLines((old) => old && old.map((l) => (l.no === no ? { ...l, ...patch } : l)));
  const run = async (call: () => Promise<LoanDetailsDto>) => {
    setBusy(true);
    setError(null);
    try {
      onDone(await call());
      setLines(null);
      setReason('');
      setAgreed(false);
    } catch (e) {
      setError((e as Error).message);
    } finally {
      setBusy(false);
    }
  };
  return (
    <section className="card loan-pay">
      <h3>План траншей по договору</h3>
      {open ? (
        <>
          <p>
            Запрос от {new Date(open.requestedAt).toLocaleDateString('ru-RU')} — {PLAN_CHANGE_STATUS[open.status]}. Причина: {open.reason}
          </p>
          <PlanDiff tranches={tranches} lines={open.lines} />
          {open.status === 'AWAITING_SIGNATURE' && (
            <label className="agent-check">
              <input type="checkbox" checked={agreed} onChange={(e) => setAgreed(e.target.checked)} /> С новым планом ознакомлен(а), сумма договора прежняя
            </label>
          )}
          <div className="row">
            {open.status === 'AWAITING_SIGNATURE' && (
              <GatedButton
                view="accent"
                size={48}
                loading={busy}
                reason={sign?.reason ?? (agreed ? null : 'Подтвердите, что ознакомились с планом')}
                onClick={() => void run(() => loansApi.signPlanChange(inn, loan.id, open.id, open.fingerprint))}
              >
                Подписать новый план
              </GatedButton>
            )}
            <GatedButton view="secondary" size={48} reason={null} onClick={() => void run(() => loansApi.cancelPlanChange(inn, loan.id, open.id))}>
              Отозвать
            </GatedButton>
          </div>
        </>
      ) : lines ? (
        <>
          {lines.map((l) => (
            <fieldset key={l.no} className="tranche-plan">
              <legend>Транш {l.no}</legend>
              <label className="loan-field">
                <span className="label">Сумма, ₽</span>
                <input type="number" step={100_000} min={0} value={l.amount} onChange={(e) => set(l.no, { amount: Number(e.target.value) })} />
              </label>
              <label className="loan-field">
                <span className="label">Когда</span>
                <input type="date" value={l.plannedOn} max={drawdownEnd} onChange={(e) => set(l.no, { plannedOn: e.target.value })} />
              </label>
              <label className="loan-field">
                <span className="label">На что</span>
                <input value={l.purpose} maxLength={120} onChange={(e) => set(l.no, { purpose: e.target.value })} />
              </label>
              <label className="loan-field">
                <span className="label">Какой документ</span>
                <input value={l.document} maxLength={120} onChange={(e) => set(l.no, { document: e.target.value })} />
              </label>
            </fieldset>
          ))}
          <label className="loan-field">
            <span className="label">Почему нужен другой план</span>
            <input value={reason} maxLength={300} onChange={(e) => setReason(e.target.value)} />
          </label>
          <div className="row">
            <GatedButton
              view="accent"
              size={48}
              loading={busy}
              reason={problem ?? (reason.trim() ? null : 'Напишите причину')}
              onClick={() => void run(() => loansApi.requestPlanChange(inn, loan.id, lines, reason))}
            >
              Отправить аналитику
            </GatedButton>
            <GatedButton view="secondary" size={48} reason={null} onClick={() => setLines(null)}>
              Не менять
            </GatedButton>
          </div>
        </>
      ) : (
        <>
          <p className="small muted">Даты, суммы и цели невыданных траншей можно изменить. Решает аналитик, новый план действует после вашей подписи. Сумма договора не меняется.</p>
          {last && (
            <p className="small">
              Прошлый запрос — {PLAN_CHANGE_STATUS[last.status]}
              {last.comment ? `: ${last.comment}` : '.'}
            </p>
          )}
          <GatedButton
            view="secondary"
            size={48}
            reason={change.reason ?? null}
            onClick={() => setLines(planned.map(({ no, amount, plannedOn, purpose, document }) => ({ no, amount, plannedOn, purpose, document })))}
          >
            Изменить план траншей
          </GatedButton>
        </>
      )}
      {error && (
        <p className="loan-bad" role="alert">
          {error}
        </p>
      )}
    </section>
  );
}
