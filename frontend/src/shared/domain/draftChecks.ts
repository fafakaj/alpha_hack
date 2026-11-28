export const checksText: Record<string, string> = {
  QUEUED: 'В очереди',
  RUNNING: 'Идёт проверка',
  PASSED: 'Пройдено',
  WARNING: 'Предупреждение',
  BLOCKED: 'Нужно исправить',
  FAILED: 'Сбой источника',
  SUPERSEDED: 'Устарело',
};
export const gates: Record<string, string> = {
  CLIENT_ACTIVE: 'Статус клиента',
  MANDATE_VALID: 'Доступ к клиенту',
  TERMS_ALLOWED: 'Условия',
  NO_DUPLICATE: 'Дубли заявок',
  DOCS_READY: 'Комплект документов',
  TURNOVER_KNOWN: 'Данные об обороте',
  DATA_FRESH: 'Актуальность данных',
  OFFER_MATCH: 'Предложение банка',
};

