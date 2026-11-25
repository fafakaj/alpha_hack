import { useEffect, useRef, useState } from 'react';
import { call, type Hint } from './api';

export function HintPanel({ path }: { path: string }) {
  const job = useRef<AbortController>();
  const [working, setWorking] = useState(false);
  const [reply, setReply] = useState<Hint>();
  const [error, setError] = useState('');
  useEffect(
    () => () => {
      job.current?.abort();
      job.current = undefined;
    },
    [],
  );

  const ask = async () => {
    if (job.current) return;
    const controller = new AbortController();
    job.current = controller;
    setWorking(true);
    setError('');
    try {
      await call<Hint>(`${path}/hint`, 'GET', undefined, undefined, {
        signal: controller.signal,
        onReply: (result) => {
          if (!controller.signal.aborted) setReply(result);
        },
      });
    } catch (e) {
      if (!controller.signal.aborted) setError((e as Error).message);
    } finally {
      if (job.current === controller) {
        job.current = undefined;
        setWorking(false);
      }
    }
  };

  return (
    <div>
      {working ? (
        <button className="subtle" type="button" onClick={() => job.current?.abort()}>
          Остановить подсказку
        </button>
      ) : (
        <button className="subtle" type="button" onClick={() => void ask()}>
          Что подготовить
        </button>
      )}
      <div aria-live="polite">
        {reply && (
          <>
            <small>{reply.mode === 'rules' ? 'Подсказка по правилам' : `Подсказка модели ${reply.model ?? ''}`}</small>
            <ul>
              {reply.points.map((point, index) => (
                <li key={index}>{point}</li>
              ))}
            </ul>
          </>
        )}
        {error && <p className="agent-alert">{error}</p>}
      </div>
    </div>
  );
}
