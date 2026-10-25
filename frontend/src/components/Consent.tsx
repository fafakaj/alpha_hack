import { Button } from '@alfalab/core-components/button';
import { Checkbox } from '@alfalab/core-components/checkbox';
import { Modal } from '@alfalab/core-components/modal';
import { useState } from 'react';
import { CONSENTS, type ConsentId } from '../domain/consents';

/**
 * Галочка согласия и его текст. Кнопка «Текст согласия» стоит вне label: нажатие открывает текст, а не ставит галочку.
 * В окне с текстом можно сразу согласиться.
 */
export function Consent({ id, checked, onChange }: { id: ConsentId; checked: boolean; onChange(checked: boolean): void }) {
  const [open, setOpen] = useState(false);
  const text = CONSENTS[id];
  return (
    <div className="consent">
      <Checkbox size={24} checked={checked} onChange={(_, { checked: value }) => onChange(value)} label={text.label} />
      <button type="button" className="link-btn consent-read" onClick={() => setOpen(true)} aria-haspopup="dialog">
        Текст согласия
      </button>
      <Modal open={open} onClose={() => setOpen(false)} size={600} wrapperProps={{ 'aria-label': text.title }}>
        <Modal.Header hasCloser={false} title={text.title} />
        <Modal.Content>
          {text.paragraphs.map((p) => (
            <p key={p}>{p}</p>
          ))}
        </Modal.Content>
        <Modal.Footer>
          <div className="row">
            <Button
              view="accent"
              size={48}
              onClick={() => {
                onChange(true);
                setOpen(false);
              }}
            >
              Согласен
            </Button>
            <Button view="secondary" size={48} onClick={() => setOpen(false)}>
              Закрыть
            </Button>
          </div>
        </Modal.Footer>
      </Modal>
    </div>
  );
}
