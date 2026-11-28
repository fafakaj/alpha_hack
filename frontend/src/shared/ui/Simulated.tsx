/**
 * Метка смоделированной операции (P13): что в прототипе делает эмулятор, а не банковская система.
 * Список совпадает с таблицей README «Что готово, а что смоделировано».
 */
export function Simulated({ what, children }: { what: string; children?: React.ReactNode }) {
  return (
    <p className="small muted simulated">
      <span className="simulated-tag">Имитация {what}</span> {children}
    </p>
  );
}
