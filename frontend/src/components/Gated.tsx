import { Button, type ButtonProps } from '@alfalab/core-components/button';
import { useId, useState, type ButtonHTMLAttributes, type MouseEventHandler, type ReactNode } from 'react';

/**
 * Кнопка, которая сейчас недоступна, не молчит (J5): причина — текстом под кнопкой, а не в title, который не видно
 * на телефоне. aria-disabled вместо disabled: на кнопку можно встать с клавиатуры, и скринридер прочитает причину.
 * Нажатие действия не выполняет и выделяет причину. Доступ всё равно проверяет сервер.
 */
function useGate(reason: string | null | undefined) {
  const id = useId();
  const [pressed, setPressed] = useState(false);
  return {
    aria: reason ? { 'aria-disabled': true as const, 'aria-describedby': id } : {},
    guard:
      <E extends { preventDefault(): void }>(onClick?: (e: E) => void) =>
      (e: E) => {
        if (!reason) return onClick?.(e);
        e.preventDefault();
        setPressed(true);
      },
    note: reason ? (
      <span id={id} className={`gated-reason ${pressed ? 'pressed' : ''}`} role={pressed ? 'alert' : undefined}>
        {reason}
      </span>
    ) : null,
  };
}

interface GatedButtonProps {
  reason: string | null | undefined;
  view?: ButtonProps['view'];
  size?: ButtonProps['size'];
  block?: boolean;
  loading?: boolean;
  /** Только для «считаем…»: занято на доли секунды, объяснять нечего */
  disabled?: boolean;
  type?: 'submit' | 'button';
  onClick?: MouseEventHandler<HTMLButtonElement>;
  children: ReactNode;
}

export function GatedButton({ reason, block, onClick, ...props }: GatedButtonProps) {
  const gate = useGate(reason);
  return (
    <span className={`gated ${block ? 'block' : ''}`}>
      <Button {...props} {...gate.aria} block={block} onClick={gate.guard(onClick)} />
      {gate.note}
    </span>
  );
}

/** То же для обычной кнопки (экран входа) */
export function GatedNativeButton({ reason, onClick, ...props }: ButtonHTMLAttributes<HTMLButtonElement> & { reason: string | null | undefined }) {
  const gate = useGate(reason);
  return (
    <span className="gated">
      <button {...props} {...gate.aria} onClick={gate.guard(onClick)} />
      {gate.note}
    </span>
  );
}

/** Экран чужой роли: что здесь, кому доступно и куда можно пойти — вместо тихой переадресации или пустой страницы */
export function NoAccess({ what, who, you, children }: { what: string; who: string; you: string; children: ReactNode }) {
  return (
    <main className="page">
      <section className="card no-access" aria-labelledby="no-access">
        <h1 id="no-access">Нет доступа</h1>
        <p>
          {what} — для роли «{who}». Вы вошли как «{you}».
        </p>
        <p className="muted">Если доступ нужен для работы, его выдаёт руководитель. Доступные вам разделы:</p>
        <div className="row">{children}</div>
      </section>
    </main>
  );
}
