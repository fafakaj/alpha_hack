import { Button } from '@alfalab/core-components/button';
import { Modal } from '@alfalab/core-components/modal';
import { GatedButton } from '../access/Gated';
import type { ReactNode } from 'react';

/**
 * Подтверждение опасного действия (сброс данных, отказ от оферты, отказ клиенту).
 * Окно Alfa Modal: фокус внутри окна, Escape и «Отмена» закрывают без действия.
 */
export function ConfirmDialog({
  open,
  title,
  confirmLabel,
  children,
  reason,
  onConfirm,
  onClose,
}: {
  open: boolean;
  title: string;
  confirmLabel: string;
  children?: ReactNode;
  /** Почему подтвердить пока нельзя (не заполнено обязательное поле) */
  reason?: string | null;
  onConfirm(): void;
  onClose(): void;
}) {
  return (
    <Modal open={open} onClose={onClose} size={500} wrapperProps={{ 'aria-label': title }}>
      <Modal.Header hasCloser={false} title={title} />
      <Modal.Content>{children}</Modal.Content>
      <Modal.Footer>
        <div className="row">
          <GatedButton
            view="accent"
            size={48}
            reason={reason}
            onClick={() => {
              onConfirm();
              onClose();
            }}
          >
            {confirmLabel}
          </GatedButton>
          <Button view="secondary" size={48} onClick={onClose}>
            Отмена
          </Button>
        </div>
      </Modal.Footer>
    </Modal>
  );
}
