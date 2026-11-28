import { useState, type ReactNode } from 'react';
import { MascotFace } from '../../shared/ui/Mascot';

export function AgentAssistant({ children }: { children: ReactNode }) {
  const [open, setOpen] = useState(false);
  const [visited, setVisited] = useState(false);
  return <details className="card agent-assistant" open={open} onToggle={e => { setOpen(e.currentTarget.open); if (e.currentTarget.open) setVisited(true); }}
    onKeyDown={e => {
      if (e.key === 'Escape') {
        setOpen(false);
        e.currentTarget.querySelector('summary')?.focus();
      }
    }}>
    <summary><MascotFace size={40} /><span>Альфакот · помощник агента<small>Подсказки по клиенту и заявке, журнал действий</small></span></summary>
    {visited && children}
  </details>;
}
