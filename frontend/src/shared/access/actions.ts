// Действия по заявке — с сервера (F3, J5-R1): нет действия — кнопки нет, allowed=false — кнопка с причиной.
// Экран сам не решает, что кому доступно: причину считает ApplicationActionCatalog.

export type ApplicationActionCode = 'CONFIRM_DRAFT' | 'ACCEPT_OFFER' | 'SIGN' | 'UPLOAD_DOCUMENT' | 'CANCEL' | 'EDIT_DRAFT' | 'SEND_DRAFT' | 'DECIDE' | 'RETRY_PIPELINE';

export interface AvailableApplicationAction {
  code: ApplicationActionCode;
  allowed: boolean;
  reasonCode?: string;
  reason?: string;
}

interface Subject {
  availableActions?: AvailableApplicationAction[];
}

/** Действие есть в списке роли — кнопку рисуем; нет — не рисуем вовсе */
export const hasAction = (a: Subject, code: ApplicationActionCode) => (a.availableActions ?? []).some((x) => x.code === code);

/** Можно сейчас */
export const canDo = (a: Subject, code: ApplicationActionCode) => (a.availableActions ?? []).some((x) => x.code === code && x.allowed);

/** Почему сейчас нельзя; null — можно */
export function whyNot(a: Subject, code: ApplicationActionCode): string | null {
  const action = (a.availableActions ?? []).find((x) => x.code === code);
  if (!action) return 'Это действие недоступно вашей роли';
  return action.allowed ? null : (action.reason ?? 'Сейчас недоступно');
}
