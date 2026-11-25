import { Switch } from '@alfalab/core-components/switch';
import { useState } from 'react';
import { ConfirmDialog } from './ConfirmDialog';
import { PERSONAS } from '../domain/personas';
import { useStore } from '../state/store';
import { publicUrl, bankUrl } from './siteUrls';

export function DemoBar({ bank = false, canControl = false }: { bank?: boolean; canControl?: boolean }) {
  const store = useStore();
  // На телефоне панель свёрнута в одну строку: «Демо ▾» и статус API; настройки — по нажатию
  const [open, setOpen] = useState(false);
  const [confirmReset, setConfirmReset] = useState(false);
  return (
    <div className={`demo-bar ${open ? 'open' : ''}`}>
      <b>Демо</b>
      <button type="button" className="demo-toggle" aria-expanded={open} aria-controls="demo-controls" onClick={() => setOpen(!open)}>
        Демо-настройки {open ? '▴' : '▾'}
      </button>
      <div id="demo-controls" className="demo-controls">
        {!bank && store.session && !store.session.registeredPersona && (
          // Нативный список: у Select из @alfalab 50.34 axe находит ошибки ARIA (combobox без имени, повтор id подписи)
          <label>
            Компания:{' '}
            <select value={store.personaId} onChange={(e) => store.switchCompany(e.target.value)}>
              {PERSONAS.map((p) => (
                <option key={p.id} value={p.id}>
                  {p.shortName}
                </option>
              ))}
            </select>
          </label>
        )}
        <span className="seg" role="group" aria-label="Роль">
          <button className={bank ? '' : 'on'} onClick={() => window.location.assign(bank ? publicUrl('/app/') : '/app/')}>
            Кабинет клиента
          </button>
          <button className={bank ? 'on' : ''} onClick={() => window.location.assign(bank ? '/backoffice/' : bankUrl('/backoffice/'))}>
            Бэк-офис банка
          </button>
        </span>
        {canControl && <span title="Имитация сбоя внешнего источника: заявка не падает, а ждёт и повторяет запрос">
          <Switch size={20} colors="inverted" checked={store.bkiDown} onChange={(_, { checked }) => void store.setBkiDown(checked)} label="БКИ недоступно" />
        </span>}
        {canControl && store.bkiDown && <span className="warn">● конвейер повторяет запросы к бюро</span>}
      </div>
      <span className="spacer" />
      <span className={`api-dot ${store.online ? 'ok' : store.online === false ? 'bad' : ''}`}>{store.online === false ? 'API недоступно' : 'API'}</span>
      {canControl && <button className="demo-reset" onClick={() => setConfirmReset(true)} aria-haspopup="dialog">
        Сбросить данные
      </button>}
      <ConfirmDialog open={confirmReset} title="Сбросить демо-данные?" confirmLabel="Сбросить" onConfirm={() => void store.reset()} onClose={() => setConfirmReset(false)}>
        <p>Все заявки, решения и действия в ленте удалятся, стенд вернётся к начальным данным. Отменить сброс нельзя.</p>
      </ConfirmDialog>
    </div>
  );
}
