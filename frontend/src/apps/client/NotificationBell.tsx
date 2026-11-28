import { BellMIcon } from '@alfalab/icons-glyph/BellMIcon';
import { useEffect, useRef, useState } from 'react';
import { NotificationList, useNotificationInbox } from '../../shared/ui/Notifications';

export function NotificationBell({ inn }: { inn: string }) {
  const base = '/companies/' + inn;
  const inbox = useNotificationInbox(base, 20);
  const unread = inbox.data?.unread ?? 0;
  const [open, setOpen] = useState(false);
  const root = useRef<HTMLDivElement>(null);
  const button = useRef<HTMLButtonElement>(null);

  useEffect(() => {
    if (!open) return;
    function closeOutside(event: Event) {
      if (event.target instanceof Node && !root.current?.contains(event.target)) setOpen(false);
    }
    function escape(event: KeyboardEvent) {
      if (event.key === 'Escape') {
        setOpen(false);
        button.current?.focus();
      }
    }
    document.addEventListener('pointerdown', closeOutside);
    document.addEventListener('focusin', closeOutside);
    document.addEventListener('keydown', escape);
    return () => {
      document.removeEventListener('pointerdown', closeOutside);
      document.removeEventListener('focusin', closeOutside);
      document.removeEventListener('keydown', escape);
    };
  }, [open]);

  return (
    <div ref={root} className="client-notices">
      <button type="button" className="client-notice-button" ref={button}
        aria-label={unread ? `Уведомления, непрочитанных: ${unread}` : 'Уведомления'}
        aria-expanded={open} aria-controls="client-notice-panel" onClick={() => setOpen(!open)}>
        <BellMIcon aria-hidden={true} />
        {unread > 0 && <span aria-hidden="true">{unread}</span>}
      </button>
      <div id="client-notice-panel" className="client-notice-panel" hidden={!open}
        onClick={(event) => { if (event.target instanceof Element && event.target.closest('a')) setOpen(false); }}>
        {open && <NotificationList base={base} inbox={inbox} />}
      </div>
    </div>
  );
}
