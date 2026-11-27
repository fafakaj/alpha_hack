import { useEffect, useLayoutEffect, useRef, useState, type ReactNode } from 'react';

const reducedMotion = () => typeof window !== 'undefined' && window.matchMedia?.('(prefers-reduced-motion: reduce)').matches;

/**
 * Появление блока при прокрутке (класс .in), с учётом prefers-reduced-motion.
 * from — откуда выезжает блок: снизу (по умолчанию), слева, справа или вырастает из центра
 */
export function Reveal({ children, delay = 0, className = '', as: Tag = 'div', from = 'up' }: { children: ReactNode; delay?: number; className?: string; as?: 'div' | 'section' | 'li' | 'ol'; from?: 'up' | 'left' | 'right' | 'zoom' }) {
  const ref = useRef<HTMLElement | null>(null);
  const [shown, setShown] = useState(reducedMotion());
  useEffect(() => {
    if (shown || !ref.current) return;
    const observer = new IntersectionObserver(
      ([entry]) => {
        if (entry.isIntersecting) {
          setShown(true);
          observer.disconnect();
        }
      },
      { threshold: 0.15 },
    );
    observer.observe(ref.current);
    return () => observer.disconnect();
  }, [shown]);
  return (
    <Tag ref={ref as never} className={`reveal ${from === 'up' ? '' : `from-${from}`} ${shown ? 'in' : ''} ${className}`} style={{ transitionDelay: `${delay}ms` }}>
      {children}
    </Tag>
  );
}

/** Счётчик, который «добегает» до значения, когда попадает в экран */
export function CountUp({ to, decimals = 0, suffix = '', prefix = '' }: { to: number; decimals?: number; suffix?: string; prefix?: string }) {
  const ref = useRef<HTMLSpanElement>(null);
  const [value, setValue] = useState(reducedMotion() ? to : 0);
  useEffect(() => {
    if (reducedMotion()) {
      setValue(to);
      return;
    }
    if (!ref.current) return;
    let frame = 0;
    const observer = new IntersectionObserver(([entry]) => {
      if (!entry.isIntersecting) return;
      observer.disconnect();
      const start = performance.now();
      const step = (now: number) => {
        const t = Math.min(1, (now - start) / 1400);
        setValue(to * (1 - Math.pow(1 - t, 3)));
        if (t < 1) frame = requestAnimationFrame(step);
      };
      frame = requestAnimationFrame(step);
      // rAF замирает в фоновых вкладках — финальное значение гарантируем таймером
      done = window.setTimeout(() => setValue(to), 1600);
    });
    let done = 0;
    observer.observe(ref.current);
    return () => {
      observer.disconnect();
      cancelAnimationFrame(frame);
      window.clearTimeout(done);
    };
  }, [to]);
  return (
    <span ref={ref}>
      {prefix}
      {value.toLocaleString('ru-RU', { minimumFractionDigits: decimals, maximumFractionDigits: decimals })}
      {suffix}
    </span>
  );
}

/**
 * FLIP-анимация списка: элементы с data-flip-key плавно переезжают на новые места,
 * новые — появляются. Нужна, чтобы было видно, как лента перестраивается под клиента.
 */
export function useFlip<T extends HTMLElement>(deps: unknown[]) {
  const ref = useRef<T>(null);
  const positions = useRef(new Map<string, DOMRect>());
  useLayoutEffect(() => {
    const root = ref.current;
    if (!root) return;
    const items = Array.from(root.querySelectorAll<HTMLElement>('[data-flip-key]'));
    const next = new Map<string, DOMRect>();
    for (const el of items) next.set(el.dataset.flipKey!, el.getBoundingClientRect());
    if (!reducedMotion() && positions.current.size > 0) {
      items.forEach((el, i) => {
        const before = positions.current.get(el.dataset.flipKey!);
        const after = next.get(el.dataset.flipKey!)!;
        if (before) {
          const dy = before.top - after.top;
          if (Math.abs(dy) > 1) el.animate([{ transform: `translateY(${dy}px)` }, { transform: 'none' }], { duration: 600, easing: 'cubic-bezier(0.22, 1, 0.36, 1)' });
        } else {
          el.animate(
            [
              { opacity: 0, transform: 'translateY(24px) scale(0.97)' },
              { opacity: 1, transform: 'none' },
            ],
            { duration: 550, delay: 60 * i, easing: 'cubic-bezier(0.22, 1, 0.36, 1)', fill: 'backwards' },
          );
        }
      });
    }
    positions.current = next;
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, deps);
  return ref;
}

/** Число, которое плавно перетекает от старого значения к новому */
export function AnimatedNumber({ value, format }: { value: number; format: (n: number) => string }) {
  const [shown, setShownState] = useState(value);
  // Откуда бежать — с того, что сейчас на экране: если значение сменилось посреди анимации, число не прыгает
  const from = useRef(value);
  const setShown = (n: number) => {
    from.current = n;
    setShownState(n);
  };
  useEffect(() => {
    if (reducedMotion() || from.current === value) {
      setShown(value);
      return;
    }
    const start = performance.now();
    const a = from.current;
    let frame = 0;
    const step = (now: number) => {
      const t = Math.min(1, (now - start) / 1200);
      setShown(a + (value - a) * (1 - Math.pow(1 - t, 3)));
      if (t < 1) frame = requestAnimationFrame(step);
    };
    frame = requestAnimationFrame(step);
    const done = window.setTimeout(() => setShown(value), 1300);
    return () => {
      cancelAnimationFrame(frame);
      window.clearTimeout(done);
    };
  }, [value]);
  return <>{format(shown)}</>;
}
