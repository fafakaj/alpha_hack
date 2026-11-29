import { Typography } from '@alfalab/core-components/typography';
import { useCallback, useEffect, useState } from 'react';
import { request } from '../../shared/api/client';
import { formatRub } from '../../shared/domain/money';
import { formatMoney } from '../../shared/domain/loans';
import { DealScheme, DealTaxes, fullDate, percent, type AgentAgreement } from '../../shared/ui/AgentDeal';
import { EmptyState, SkeletonRows } from '../../shared/ui/Loading';

interface BankAgent {
  agentId: string;
  name: string;
  organization: string;
  agreement: AgentAgreement;
  activeClients: number;
  accruals: number;
  accruedTotal: number;
  currentAct: number;
  currentActPayoutDue: string;
}

/**
 * Агенты банка: на каком основании работают, по каким условиям и что банк должен им по текущему акту.
 * В пилоте один способ сотрудничества — агентский договор с ИП на УСН «Доходы».
 */
export function BackofficeAgents() {
  const [agents, setAgents] = useState<BankAgent[]>();
  const [error, setError] = useState('');
  const load = useCallback(async () => {
    try {
      setAgents(await request<BankAgent[]>('GET', '/backoffice/agents'));
      setError('');
    } catch (e) {
      setError((e as Error).message);
    }
  }, []);
  useEffect(() => void load(), [load]);
  const act = agents?.reduce((s, a) => s + a.currentAct, 0) ?? 0;
  const due = agents?.[0]?.currentActPayoutDue;
  return (
    <main className="page">
      <div className="page-head">
        <Typography.Title tag="h1" view="medium">
          Агенты
        </Typography.Title>
        <p>Агенты работают от имени банка по агентскому договору. Клиент даёт им доступ сам и ничего им не платит.</p>
      </div>
      <section className="card" aria-labelledby="deal-title">
        <h3 id="deal-title">Кто с кем и о чём договорился</h3>
        <DealScheme you="bank" agreement={agents?.[0]?.agreement} />
        <div style={{ marginTop: 16 }}>
          <DealTaxes bank agreement={agents?.[0]?.agreement} />
        </div>
      </section>
      <section className="card" aria-labelledby="agents-list-title" style={{ marginTop: 20 }}>
        <h3 id="agents-list-title">Договоры и вознаграждение</h3>
        {due && (
          <p className="small muted" style={{ margin: '4px 0 12px' }}>
            Акт за текущий месяц: {formatMoney(act)}, перечислить до {fullDate(due)}. По овердрафту вознаграждение начисляется с каждой суммы, взятой из лимита.
          </p>
        )}
        {error && (
          <p role="alert">
            Агенты не загрузились: {error}{' '}
            <button type="button" className="link-btn" onClick={() => void load()}>Повторить</button>
          </p>
        )}
        {!agents && !error && <SkeletonRows rows={2} label="Загружаем агентов…" />}
        {agents?.length === 0 && <EmptyState compact><p>Договоров с агентами пока нет.</p></EmptyState>}
        {!!agents?.length && (
          <div className="table-scroll" tabIndex={0} role="region" aria-label="Агентские договоры">
            <table className="table">
              <thead>
                <tr>
                  <th>Агент</th>
                  <th>Договор</th>
                  <th className="num">Ставка</th>
                  <th className="num">Клиенты</th>
                  <th className="num">Начислено</th>
                  <th className="num">В текущем акте</th>
                </tr>
              </thead>
              <tbody>
                {agents.map((a) => (
                  <tr key={a.agentId}>
                    <th scope="row">
                      {a.name}
                      <div className="small muted">{a.agreement.legalName} · ИНН {a.agreement.inn}</div>
                    </th>
                    <td>
                      <span style={{ whiteSpace: 'nowrap' }}>№ {a.agreement.number}</span>
                      <div className="small muted">от {fullDate(a.agreement.signedOn)} · УСН {percent(a.agreement.taxRate ?? 0.06)}, без НДС</div>
                    </td>
                    <td className="num">
                      {percent(a.agreement.rate ?? 0.005)}
                      <div className="small muted">до {formatRub(a.agreement.maxAmount ?? 150000)}</div>
                    </td>
                    <td className="num">
                      {a.activeClients}
                      <div className="small muted">с доступом</div>
                    </td>
                    <td className="num">
                      {formatMoney(a.accruedTotal)}
                      <div className="small muted">начислений: {a.accruals}</div>
                    </td>
                    <td className="num">{formatMoney(a.currentAct)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>
    </main>
  );
}
