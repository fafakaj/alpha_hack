import { useCallback, useEffect, useRef, useState, type InputHTMLAttributes } from 'react';

/** Какую границу задело значение: подсказка встаёт у этого края поля */
export type LimitSide = 'min' | 'max';
interface Hint {
  side: LimitSide;
  text: string;
  key: number;
}

/** Сколько висит подсказка о границе */
export const LIMIT_HINT_MS = 5000;

/** Число из ввода: пробелы-разделители тысяч и запятая допустимы. Пустое или не число — null */
export function parseLimitInput(raw: number | string | null | undefined): number | null {
  if (raw === null || raw === undefined) return null;
  const text = String(raw).trim().replace(/[\s  ]/g, '').replace(',', '.');
  if (!text || !/^-?\d*\.?\d*$/.test(text) || text === '.' || text === '-') return null;
  const value = Number(text);
  return Number.isFinite(value) ? value : null;
}

/**
 * Значение за границей. Максимум проверяем сразу на вводе: лишние цифры число только увеличивают.
 * Минимум — когда клиент закончил ввод (blur/Enter): по дороге к «150 000» поле законно бывает «1».
 */
export function limitBreach(raw: number | string | null | undefined, min: number | undefined, max: number | undefined, phase: 'input' | 'commit'): { side: LimitSide; value: number } | null {
  const value = parseLimitInput(raw);
  if (value === null) return null;
  if (max !== undefined && value > max) return { side: 'max', value: max };
  if (phase === 'commit' && min !== undefined && value < min) return { side: 'min', value: min };
  return null;
}

/** Подсказка «Максимум — …» / «Минимум — …» на 5 секунд */
export function useLimitHint() {
  const [hint, setHint] = useState<Hint | null>(null);
  const timer = useRef<number>();
  useEffect(() => () => window.clearTimeout(timer.current), []);
  const show = useCallback((side: LimitSide, text: string) => {
    window.clearTimeout(timer.current);
    setHint({ side, text, key: Date.now() });
    timer.current = window.setTimeout(() => setHint(null), LIMIT_HINT_MS);
  }, []);
  return { hint, show };
}

export function limitText(side: LimitSide, shown: string) {
  return `${side === 'max' ? 'Больше нельзя: максимум' : 'Меньше нельзя: минимум'} — ${shown}`;
}

export function LimitHintView({ hint }: { hint: Hint | null }) {
  return (
    <span className="limit-hint-slot" role="status" aria-live="polite">
      {hint && (
        <span key={hint.key} className={`limit-hint ${hint.side}`}>
          {hint.text}
        </span>
      )}
    </span>
  );
}

const plain = (n: number) => n.toLocaleString('ru-RU');

type FieldProps = Omit<InputHTMLAttributes<HTMLInputElement>, 'value' | 'onChange' | 'min' | 'max'> & {
  value: string | number;
  min?: number;
  max?: number;
  /** Как показать границу в подсказке, например «5 000 000 ₽» */
  format?: (n: number) => string;
  onValue(text: string): void;
};

/** Числовое поле с границами: больше максимума — сразу максимум, меньше минимума — минимум после ввода; рядом подсказка */
export function LimitedInput({ value, min, max, format = plain, onValue, onBlur, onKeyDown, className, ...rest }: FieldProps) {
  const { hint, show } = useLimitHint();
  function apply(raw: string, phase: 'input' | 'commit') {
    const hit = limitBreach(raw, min, max, phase);
    if (!hit) return false;
    onValue(String(hit.value));
    show(hit.side, limitText(hit.side, format(hit.value)));
    return true;
  }
  return (
    <span className={`limit-field ${className ?? ''}`.trim()}>
      <input
        {...rest}
        min={min}
        max={max}
        value={value}
        onChange={(e) => {
          if (!apply(e.target.value, 'input')) onValue(e.target.value);
        }}
        onBlur={(e) => {
          apply(e.target.value, 'commit');
          onBlur?.(e);
        }}
        onKeyDown={(e) => {
          if (e.key === 'Enter') apply(e.currentTarget.value, 'commit');
          onKeyDown?.(e);
        }}
      />
      <LimitHintView hint={hint} />
    </span>
  );
}
