import { Button } from '@alfalab/core-components/button';
import { Modal } from '@alfalab/core-components/modal';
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
  disabled,
  onConfirm,
  onClose,
}: {
  open: boolean;
  title: string;
  confirmLabel: string;
  children?: ReactNode;
  /** Кнопка подтверждения недоступна, пока не заполнено обязательное поле */
  disabled?: boolean;
  onConfirm(): void;
  onClose(): void;
}) {
  return (
    <Modal open={open} onClose={onClose} size={500} wrapperProps={{ 'aria-label': title }}>
      <Modal.Header hasCloser={false} title={title} />
      <Modal.Content>{children}</Modal.Content>
      <Modal.Footer>
        <div className="row">
          <Button
            view="accent"
            size={48}
            disabled={disabled}
            onClick={() => {
              onConfirm();
              onClose();
            }}
          >
            {confirmLabel}
          </Button>
          <Button view="secondary" size={48} onClick={onClose}>
            Отмена
          </Button>
        </div>
      </Modal.Footer>
    </Modal>
  );
}
