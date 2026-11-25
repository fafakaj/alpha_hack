import { useEffect, useLayoutEffect, useRef, useState, type ReactNode } from 'react';
import { createPortal } from 'react-dom';

const GAP = 8;
const EDGE = 12;

/**
 * Тултип с причиной (J5-R2): наведение, фокус и нажатие — поэтому работает мышью, с клавиатуры и пальцем. Закрывается
 * по Escape, прокрутке и уходу; на сам тултип можно навести курсор (WCAG 1.4.13). Скринридеру тот же текст отдаёт
 * aria-describedby кнопки, поэтому тултип от него скрыт — иначе причина читалась бы дважды.
 */
export function ReasonTip({ reason, block, children }: { reason: string | null | undefined; block?: boolean; children: ReactNode }) {
  const anchor = useRef<HTMLSpanElement>(null);
  const tip = useRef<HTMLDivElement>(null);
  const timer = useRef(0);
  const [open, setOpen] = useState(false);
  const [pos, setPos] = useState<{ left: number; top: number } | null>(null);
  const shown = open && !!reason;

  const show = () => {
    window.clearTimeout(timer.current);
    setOpen(true);
  };
  const hide = () => {
    window.clearTimeout(timer.current);
    // Пауза, чтобы успеть перевести курсор на тултип
    timer.current = window.setTimeout(() => setOpen(false), 120);
  };
  useEffect(() => () => window.clearTimeout(timer.current), []);

  useLayoutEffect(() => {
    if (!shown || !anchor.current || !tip.current) return setPos(null);
    const a = anchor.current.getBoundingClientRect();
    const t = tip.current.getBoundingClientRect();
    const left = Math.max(EDGE, Math.min(a.left + a.width / 2 - t.width / 2, window.innerWidth - t.width - EDGE));
    const above = a.top - t.height - GAP;
    setPos({ left, top: above >= EDGE ? above : a.bottom + GAP });
  }, [shown, reason]);

  useEffect(() => {
    if (!shown) return;
    const close = () => setOpen(false);
    const onKey = (e: KeyboardEvent) => e.key === 'Escape' && close();
    // Нажали мимо: на телефоне другого способа закрыть нет
    const onDown = (e: PointerEvent) => !anchor.current?.contains(e.target as Node) && !tip.current?.contains(e.target as Node) && close();
    window.addEventListener('scroll', close, true);
    window.addEventListener('resize', close);
    window.addEventListener('keydown', onKey);
    window.addEventListener('pointerdown', onDown);
    return () => {
      window.removeEventListener('scroll', close, true);
      window.removeEventListener('resize', close);
      window.removeEventListener('keydown', onKey);
      window.removeEventListener('pointerdown', onDown);
    };
  }, [shown]);

  return (
    <span
      ref={anchor}
      className={`reason-anchor ${block ? 'block' : ''}`}
      onPointerEnter={(e) => e.pointerType === 'mouse' && show()}
      onPointerLeave={(e) => e.pointerType === 'mouse' && hide()}
      onFocus={show}
      onBlur={hide}
      onClick={show}
    >
      {children}
      {shown &&
        createPortal(
          <div ref={tip} className="reason-tip" aria-hidden="true" style={pos ?? { left: 0, top: 0, visibility: 'hidden' }} onPointerEnter={show} onPointerLeave={hide}>
            {reason}
          </div>,
          document.body,
        )}
    </span>
  );
}
