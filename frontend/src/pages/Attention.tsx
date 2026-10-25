import { Button } from '@alfalab/core-components/button';
import { Typography } from '@alfalab/core-components/typography';
import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { api } from '../api/client';
import { StatusBadge } from '../components/StatusBadge';
import { formatRubShort, formatTime } from '../domain/money';
import { productById } from '../domain/products';
import type { LoanApplication } from '../domain/types';
import { useStore } from '../state/store';

/**
 * «Требуют внимания»: заявки, которые конвейер не может продвинуть сам — источник недоступен дольше обычного
 * (эскалация после 6 попыток) или шаг упал после всех повторов (dead letter). Аналитик видит причину и перезапускает шаг.
 */
export function Attention() {
  const { applications, restartPipeline } = useStore();
  const [items, setItems] = useState<LoanApplication[] | null>(null);
  const statusKey = applications.map((a) => a.id + a.status + (a.pipelineIssue ?? '')).join();
  useEffect(() => {
    api
      .attention()
      .then(setItems)
      .catch(() => setItems([]));
  }, [statusKey]);

  return (
    <main className="page">
      <div className="page-head">
        <Typography.Title tag="h1" view="medium">
          Требуют внимания
        </Typography.Title>
        <p>
          Заявки, которые конвейер не может продвинуть сам. Клиент в это время видит «Проверка задерживается» и ничего не делает. Повторы обогащения не
          запрашивают БКИ заново — ответы уже ответивших источников сохранены.
        </p>
      </div>
      {items === null ? (
        <p className="muted">Загружаем…</p>
      ) : items.length === 0 ? (
        <div className="card">
          <b>Всё работает</b>
          <p className="muted small" style={{ margin: '6px 0 0' }}>
            Чтобы увидеть, как это выглядит: включите в демо-панели «БКИ недоступно» и отправьте заявку — после 6 неудачных попыток она появится здесь.
          </p>
        </div>
      ) : (
        <div className="stack">
          {items.map((a) => (
            <div key={a.id} className="card attention-card">
              <div className="row between">
                <div>
                  <Link to={`/backoffice/${a.id}`}>
                    <b>
                      {a.number} · {a.companyName || `ИНН ${a.companyInn}`}
                    </b>
                  </Link>
                  <div className="small muted">
                    {productById(a.productId).name} · {formatRubShort(a.amount)} · обновлена {formatTime(a.updatedAt)} · попыток обогащения: {a.enrichmentRetries}
                  </div>
                </div>
                <StatusBadge status={a.status} />
              </div>
              <p className="small" style={{ margin: '10px 0' }}>
                {a.pipelineIssue}
              </p>
              <Button view="accent" size={40} onClick={() => void restartPipeline(a.id).then(() => api.attention().then(setItems)).catch(() => undefined)}>
                Перезапустить шаг
              </Button>
            </div>
          ))}
        </div>
      )}
    </main>
  );
}
