/** Пояснение у закрытого поля. Компонент принимает только подписи. */
export function Hidden({ label, who = 'банку' }: { label: string; who?: string }) {
  return <p className="small muted"><strong>{label}</strong> · Видно только {who}</p>;
}
