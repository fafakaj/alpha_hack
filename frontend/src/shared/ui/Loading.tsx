import { useEffect, useState, type ReactNode } from 'react';
import '../../loading.css';
import { Mascot } from './Mascot';
import { MascotLoader } from './MascotLoader';

/**
 * Индикаторы ожидания. Смысл всегда в тексте (его читает скринридер), кот и полосы — украшение с aria-hidden.
 * Короткое ожидание внутри карточки — InlineLoader, вся страница — PageLoader, долгий процесс по этапам — StepProgress.
 * Движение — только transform и opacity; при prefers-reduced-motion полоса стоит, кот — неподвижный кадр.
 */

/** Полоса прогресса. value 0…1 — известная доля, без value — бегущая полоса. Без label — чисто декоративная */
export function ProgressBar({ value, label, className = '' }: { value?: number; label?: string; className?: string }) {
  const known = value !== undefined;
  const share = known ? Math.max(0, Math.min(1, value)) : 0;
  const a11y = label
    ? { role: 'progressbar' as const, 'aria-label': label, ...(known ? { 'aria-valuemin': 0, 'aria-valuemax': 100, 'aria-valuenow': Math.round(share * 100) } : {}) }
    : { 'aria-hidden': true as const };
  return (
    <span className={`pbar ${known ? '' : 'indeterminate'} ${className}`} {...a11y}>
      <span className="pbar-fill" style={known ? { transform: `scaleX(${share})` } : undefined} />
    </span>
  );
}

/** Ожидание внутри карточки: маленький кот со стрелкой секундомера, подпись и бегущая полоса */
export function InlineLoader({ title, cat = true, className = '' }: { title: string; cat?: boolean; className?: string }) {
  return (
    <div className={`inline-loader ${className}`}>
      {cat && (
        <span className="il-cat" aria-hidden="true">
          <img src="/mascot/alfakot-wait-still.webp" alt="" width={64} height={56} draggable={false} />
        </span>
      )}
      <span className="il-body">
        <span className="il-title" role="status">
          {title}
        </span>
        <ProgressBar />
      </span>
    </div>
  );
}

/** Загрузка всей страницы: Альфакот по центру, страница помечена как занятая */
export function PageLoader({ title, children }: { title: string; children?: ReactNode }) {
  return (
    <main className="page" aria-busy="true">
      <MascotLoader title={title} />
      {children}
    </main>
  );
}

/** Каркас строк, пока грузится список или таблица: место под данные не прыгает */
export function SkeletonRows({ rows = 3, label }: { rows?: number; label: string }) {
  return (
    <div className="skeleton-rows">
      <span className="visually-hidden" role="status">
        {label}
      </span>
      {Array.from({ length: rows }, (_, i) => (
        <span key={i} className="sk-row" aria-hidden="true" style={{ animationDelay: `${i * 90}ms` }}>
          <i />
          <span>
            <b />
            <b />
          </span>
        </span>
      ))}
    </div>
  );
}

/** Шаг идёт сам по таймеру, пока не придёт настоящий сигнал: подсказка, что работа движется, а не зависла */
export function useTickingStep(total: number, everyMs = 1400, active = true) {
  const [step, setStep] = useState(0);
  useEffect(() => {
    if (!active) return;
    setStep(0);
    const t = window.setInterval(() => setStep((s) => Math.min(total - 1, s + 1)), everyMs);
    return () => window.clearInterval(t);
  }, [total, everyMs, active]);
  return step;
}

/**
 * Долгий процесс по этапам: кот в позе «жду», список этапов с галочками и общая полоса.
 * active — индекс текущего этапа; всё, что до него, отмечено сделанным. done — все этапы пройдены.
 */
export function StepProgress({ title, steps, active = 0, states, done = false, cat = true, quiet = false, className = '' }: {
  title: string;
  steps: string[];
  active?: number;
  /** Этапы идут параллельно — состояние каждого: ok — готово, run — идёт, wait — в очереди */
  states?: Array<'ok' | 'run' | 'wait'>;
  done?: boolean;
  cat?: boolean;
  /** Рядом уже есть живой текст про ожидание — заголовок этапов не объявляем второй раз */
  quiet?: boolean;
  className?: string;
}) {
  const current = done ? steps.length : Math.max(0, Math.min(steps.length - 1, active));
  const stateOf = (i: number) => (states ? states[i] : i < current ? 'ok' : i === current ? 'run' : 'wait');
  const finished = steps.filter((_, i) => stateOf(i) === 'ok').length;
  const share = done ? 1 : states ? Math.max(0.08, finished / steps.length) : (current + 0.5) / steps.length;
  const now = steps.find((_, i) => stateOf(i) === 'run');
  return (
    <div className={`step-progress ${done ? 'done' : ''} ${className}`}>
      {cat && <Mascot pose="wait" height={74} className="sp-cat" />}
      <div className="sp-body">
        <b className="sp-title" role={quiet ? undefined : 'status'}>
          {title}
          {!done && now && <span className="visually-hidden">: {now}</span>}
        </b>
        <ProgressBar value={share} />
        <ol className="sp-steps" aria-hidden="true">
          {steps.map((s, i) => (
            <li key={s} className={stateOf(i)}>
              <i>{stateOf(i) === 'ok' ? '✓' : ''}</i>
              {s}
            </li>
          ))}
        </ol>
      </div>
    </div>
  );
}

/** Пустое состояние: кот машет лапой, рядом объяснение и следующий шаг */
export function EmptyState({ children, action, compact = false }: { children: ReactNode; action?: ReactNode; compact?: boolean }) {
  return (
    <div className={`empty-state ${compact ? 'compact' : ''}`}>
      <Mascot pose="hello" height={compact ? 72 : 110} className="es-cat" />
      <div className="es-body">
        {children}
        {action && <div className="es-action">{action}</div>}
      </div>
    </div>
  );
}
