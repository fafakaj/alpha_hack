import { useEffect, useLayoutEffect, useRef, useState } from 'react';
import { outcomeTitle, paymentCushion, reliability } from './DecisionPassport';
import { TRACKER_STAGES, stageOf } from '../domain/status';
import { productById } from '../domain/products';
import type { AppStatus, LoanApplication } from '../domain/types';
import { Mascot, MascotJump } from './Mascot';
import { ProgressBar } from './Loading';

const STEP_MS = 700;
const reducedMotion = () => window.matchMedia?.('(prefers-reduced-motion: reduce)').matches;

/**
 * Показываемый этап «догоняет» фактический по одному шагу: конвейер работает за секунды,
 * а клиент видит, как заявка проходит каждый этап. Старые заявки открываются сразу на своём этапе.
 * Этап считает страница заявки: по нему же рисуются бейдж статуса и панель действий, чтобы они не обгоняли трекер.
 */
export function useReplayedStage(actual: number, freshSince: number) {
  const fresh = Date.now() - freshSince < 20_000 && !reducedMotion();
  const [shown, setShown] = useState(fresh ? Math.min(actual, 0) : actual);
  useEffect(() => {
    if (shown >= actual) {
      if (shown > actual) setShown(actual);
      return;
    }
    const t = window.setTimeout(() => setShown((s) => s + 1), STEP_MS);
    return () => window.clearTimeout(t);
  }, [shown, actual]);
  return shown;
}

/** Статус, который видит клиент: пока трекер догоняет конвейер — статус проигрываемого этапа */
export function shownStatus(app: LoanApplication, shown: number): AppStatus {
  return shown < stageOf(app) ? TRACKER_STAGES[Math.max(0, shown)].statuses[0] : app.status;
}

export function LiveTracker({ app, shown, bkiDown }: { app: LoanApplication; shown: number; bkiDown: boolean }) {
  const actual = stageOf(app);
  const finished = app.status === 'DISBURSED';
  const catchingUp = shown < actual;
  const target = finished && !catchingUp ? TRACKER_STAGES.length - 1 : Math.max(0, shown);
  const rail = useRail(target);

  // Кот с конфетти — только когда клиент своими глазами увидел зачисление
  const sawProgress = useRef(!finished);
  const [celebrate, setCelebrate] = useState(false);
  useEffect(() => {
    if (finished && !catchingUp && sawProgress.current) setCelebrate(true);
    if (!finished) sawProgress.current = true;
  }, [finished, catchingUp]);
  useEffect(() => {
    if (!celebrate) return;
    const timer = window.setTimeout(() => setCelebrate(false), 5600);
    return () => window.clearTimeout(timer);
  }, [celebrate]);

  const total = TRACKER_STAGES.length;
  const allDone = finished && !catchingUp;
  return (
    <div className="live-tracker" ref={rail.ref}>
      {shown >= 0 && app.status !== 'CANCELLED' && (
        <div className="lt-overall" aria-hidden="true">
          <span>{allDone ? 'Все этапы пройдены' : `Этап ${Math.min(total, shown + 1)} из ${total}`}</span>
          <ProgressBar value={allDone ? 1 : (shown + 0.5) / total} />
        </div>
      )}
      <div className="lt-rail" aria-hidden style={{ top: rail.top, height: rail.height }}>
        <div className="lt-fill" style={{ height: rail.fill }} />
        {!finished && shown >= 0 && app.status !== 'REJECTED' && <div className="lt-packet" style={{ top: rail.fill }} />}
      </div>
      <ol>
        {TRACKER_STAGES.map((s, i) => {
          const done = i < shown || (finished && !catchingUp);
          const isCurrent = i === shown && !(finished && !catchingUp);
          const real = isCurrent && !catchingUp;
          const warn = real && (app.status === 'NEED_INFO' || app.status === 'COUNTER_OFFER' || (app.status === 'ENRICHMENT' && bkiDown) || app.delay !== undefined);
          const bad = real && app.status === 'REJECTED';
          let hint = s.hint;
          if (real && app.status === 'NEED_INFO')
            hint = app.infoRequest?.byAnalyst
              ? `Аналитик просит: ${app.infoRequest.what}`
              : 'Нужна выписка по счёту — загрузите её в блоке «Нужна выписка по расчётному счёту»';
          if (real && app.status === 'ENRICHMENT' && bkiDown) hint = `Кредитное бюро не отвечает, повторяем запрос (попытка ${app.enrichmentRetries + 1}). Заявка не потеряется.`;
          // Конвейер исчерпал повторы: текст для клиента — с сервера, банк уже видит заявку в «Требуют внимания»
          if (real && app.delay) hint = app.delay.message;
          if (real && app.status === 'MANUAL_REVIEW') hint = `Заявку смотрит кредитный аналитик, обычно ${productById(app.productId).reviewTime}`;
          if (real && ['APPROVED', 'COUNTER_OFFER', 'REJECTED'].includes(app.status)) hint = outcomeTitle(app.status as 'APPROVED');
          const working = isCurrent && (catchingUp || ['SUBMITTED', 'VALIDATION', 'ENRICHMENT', 'SCORING', 'MANUAL_REVIEW', 'SIGNING'].includes(app.status));
          const state = done ? 'done' : isCurrent ? 'current' : 'todo';
          return (
            <li key={s.key} className={`lt-step ${state} ${warn ? 'warn' : ''} ${bad ? 'bad' : ''}`} aria-current={isCurrent ? 'step' : undefined}>
              <span className={`lt-dot ${working ? 'working' : ''}`}>{done ? <Check /> : bad ? '×' : i + 1}</span>
              <div className="lt-body">
                {working && !warn && <Mascot pose="wait" height={52} className="lt-cat" />}
                <div className="lt-title">{s.title}</div>
                {(isCurrent || done) && <div className="lt-hint">{hint}</div>}
                {s.key === 'enrich' && (done || isCurrent) && app.checks.length > 0 && <SourceChecks app={app} />}
                {s.key === 'score' && done && app.decision && (
                  <div className="lt-chips">
                    <span>Надёжность: {reliability(app.decision)}</span>
                    <span>{paymentCushion(app.decision)}</span>
                    <span>{app.decision.decidedBy === 'auto' ? 'Без участия человека' : 'Проверил аналитик'}</span>
                  </div>
                )}
              </div>
            </li>
          );
        })}
      </ol>
      <p className="sr-only" aria-live="polite">
        {finished && !catchingUp
          ? 'Деньги на счёте'
          : shown < 0
            ? app.status === 'CANCELLED'
              ? 'Заявка отменена'
              : 'Заявка ещё не отправлена в банк'
            : `Этап ${shown + 1} из ${TRACKER_STAGES.length}: ${TRACKER_STAGES[shown].title}`}
      </p>
      {celebrate && <MascotJump onComplete={() => setCelebrate(false)} />}
    </div>
  );
}

/** Линия трекера считается по реальным центрам точек: шаги разной высоты, списки фактов раскрываются */
function useRail(target: number) {
  const ref = useRef<HTMLDivElement>(null);
  const [rail, setRail] = useState({ top: 16, height: 0, fill: 0 });
  useLayoutEffect(() => {
    const root = ref.current;
    if (!root) return;
    const measure = () => {
      const dots = Array.from(root.querySelectorAll<HTMLElement>('.lt-dot'));
      if (dots.length === 0) return;
      const base = root.getBoundingClientRect().top;
      const centers = dots.map((d) => {
        const r = d.getBoundingClientRect();
        return r.top - base + r.height / 2;
      });
      const top = centers[0];
      setRail({ top, height: centers[centers.length - 1] - top, fill: centers[Math.min(target, centers.length - 1)] - top });
    };
    measure();
    const observer = new ResizeObserver(measure);
    observer.observe(root);
    return () => observer.disconnect();
  }, [target]);
  return { ref, ...rail };
}

function SourceChecks({ app }: { app: LoanApplication }) {
  return (
    <ul className="lt-checks">
      {app.checks.map((c, i) => (
        <li key={c.source} className={c.ok ? 'ok' : 'flag'} style={{ animationDelay: `${i * 110}ms` }}>
          <span className="lt-check-icon">{c.ok ? <Check /> : '!'}</span>
          <span>
            <b>{c.source}</b>
            <span>{c.result}</span>
          </span>
        </li>
      ))}
    </ul>
  );
}

function Check() {
  return (
    <svg width="14" height="14" viewBox="0 0 14 14" aria-hidden>
      <path className="check-path" d="M3 7.5l2.6 2.6L11 4.5" fill="none" stroke="currentColor" strokeWidth="2.2" strokeLinecap="round" strokeLinejoin="round" />
    </svg>
  );
}
