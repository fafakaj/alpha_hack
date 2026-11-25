import type { ReactNode } from 'react';

/** Поле, которое этой роли не показывают: говорим, что оно есть и чьё, вместо пустого места (J5-R3). Значения в ответе сервера нет */
export function BankOnly({ what, children = 'Видно только банку' }: { what: string; children?: ReactNode }) {
  return (
    <p className="bank-only">
      <span className="bank-only-lock" aria-hidden="true" />
      <span>
        <b>{what}.</b> {children}
      </span>
    </p>
  );
}
