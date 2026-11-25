import { useState, type ReactNode } from 'react';

/** Демо-панель собирается только на демо-стенде: VITE_DEMO=false убирает её из сборки */
export const DEMO = import.meta.env.VITE_DEMO !== 'false';

const host = (port: string) => `${window.location.protocol}//${window.location.hostname}:${port}`;
/** Бэк-офис живёт на своём входе (J11): адрес — из сборки, по умолчанию порт 3001 того же узла */
export const bankUrl = () => `${(import.meta.env.VITE_BANK_URL as string | undefined) || host('3001')}/backoffice/`;
export const publicUrl = () => (import.meta.env.VITE_PUBLIC_URL as string | undefined) || host('3000');

/** Панель демо: настройки роли и переход между входами. На телефоне свёрнута в одну строку */
export function DemoBar({ online, children }: { online: boolean | null; children: ReactNode }) {
  const [open, setOpen] = useState(false);
  if (!DEMO) return null;
  return (
    <div className={`demo-bar ${open ? 'open' : ''}`}>
      <b>Демо</b>
      <button type="button" className="demo-toggle" aria-expanded={open} aria-controls="demo-controls" onClick={() => setOpen(!open)}>
        Демо-настройки {open ? '▴' : '▾'}
      </button>
      <div id="demo-controls" className="demo-controls">
        {children}
      </div>
      <span className="spacer" />
      <span className={`api-dot ${online ? 'ok' : online === false ? 'bad' : ''}`}>{online === false ? 'API недоступно' : 'API'}</span>
    </div>
  );
}
