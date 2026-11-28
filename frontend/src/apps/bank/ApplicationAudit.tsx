import { formatTime } from '../../shared/domain/money';
import { STATUS_LABEL } from '../../shared/domain/status';
import type { AppEvent } from '../../shared/domain/types';

const roles: Record<string, string> = {
  AGENT: 'Агент',
  CLIENT: 'Клиент',
  UNDERWRITER: 'Аналитик',
  SYSTEM: 'Система',
};

export function ApplicationAudit({ events, policyVersion }: { events: AppEvent[]; policyVersion?: string }) {
  return (
    <section className="card application-audit" aria-labelledby="audit-title">
      <h3 id="audit-title">Аудит</h3>
      <ol className="audit-log">
        {events.map((event, index) => {
          const role = roles[event.role ?? ''];
          return (
            <li key={index}>
              <time dateTime={new Date(event.at).toISOString()}>
                {formatTime(event.at)}
                <small>{new Date(event.at).toLocaleDateString('ru-RU')}</small>
              </time>
              <div className="audit-event">
                <strong>{STATUS_LABEL[event.to]}</strong>
                {event.note && <p>{event.note}</p>}
              </div>
              <div className="audit-actor">
                {event.actor}
                {role && !event.actor.startsWith(role) && <small>{role}</small>}
              </div>
            </li>
          );
        })}
      </ol>
      {policyVersion && <p className="small muted">Политика: {policyVersion}</p>}
    </section>
  );
}
