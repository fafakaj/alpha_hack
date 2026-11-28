import { Switch } from '@alfalab/core-components/switch';
import { useState, type ReactNode } from 'react';
import { ConfirmDialog } from './ConfirmDialog';
import { PERSONAS } from '../domain/personas';
import { useStore } from '../state/store';
import { publicUrl, bankUrl } from './siteUrls';

export function DemoBar({ bank = false, canControl = false, children }: { bank?: boolean; canControl?: boolean; children?: ReactNode }) {
  const store = useStore();
  // На телефоне панель свёрнута в одну строку: «Демо ▾» и статус API; настройки — по нажатию
  const [open, setOpen] = useState(false);
  const [confirmReset, setConfirmReset] = useState(false);
  const current = PERSONAS.find((p) => p.id === store.personaId);
  return (
    <div className={`demo-bar ${open ? 'open' : ''}`}>
      <span className="demo-badge">Демо</span>
      <button type="button" className="demo-toggle" aria-expanded={open} aria-controls="demo-controls" onClick={() => setOpen(!open)}>
        Настройки <span className="demo-chevron" aria-hidden="true" />
      </button>
      <div id="demo-controls" className="demo-controls">
        {!bank && store.session && !store.session.registeredPersona && (
          // Нативный список: у Select из @alfalab 50.34 axe находит ошибки ARIA (combobox без имени, повтор id подписи)
          // Плашка компании: буква-аватар и название; сам выбор — прозрачный нативный список поверх плашки
          <label className="demo-company">
            <span className="demo-avatar" aria-hidden="true">{initial(current?.shortName)}</span>
            <span className="demo-company-name" aria-hidden="true">{current?.shortName ?? 'Компания'}</span>
            <span className="demo-chevron" aria-hidden="true" />
            <span className="sr-only">Компания</span>
            <select value={store.personaId} onChange={(e) => store.switchCompany(e.target.value)}>
              {PERSONAS.map((p) => (
                <option key={p.id} value={p.id}>
                  {p.shortName}
                </option>
              ))}
            </select>
          </label>
        )}
        <span className={`seg ${bank ? 'bank' : 'client'}`} role="group" aria-label="Роль">
          <span className="seg-thumb" aria-hidden="true" />
          <button className={bank ? '' : 'on'} aria-pressed={!bank} onClick={() => window.location.assign(bank ? publicUrl('/app/') : '/app/')}>
            Кабинет клиента
          </button>
          <button className={bank ? 'on' : ''} aria-pressed={bank} onClick={() => window.location.assign(bank ? '/backoffice/' : bankUrl('/backoffice/'))}>
            Бэк-офис банка
          </button>
        </span>
        {canControl && <span className="demo-switch" title="Имитация сбоя внешнего источника: заявка не падает, а ждёт и повторяет запрос">
          <Switch size={20} checked={store.bkiDown} onChange={(_, { checked }) => void store.setBkiDown(checked)} label="БКИ недоступно" />
        </span>}
        {canControl && store.bkiDown && <span className="warn">● конвейер повторяет запросы к бюро</span>}
      </div>
      <span className="spacer" />
      <span className={`api-dot ${store.online ? 'ok' : store.online === false ? 'bad' : ''}`}>{store.online === false ? 'API недоступно' : store.online ? 'API работает' : 'API'}</span>
      {children}
      {canControl && <button className="demo-reset" onClick={() => setConfirmReset(true)} aria-haspopup="dialog">
        Сбросить данные
      </button>}
      <ConfirmDialog open={confirmReset} title="Сбросить демо-данные?" confirmLabel="Сбросить" onConfirm={() => void store.reset()} onClose={() => setConfirmReset(false)}>
        <p>Все заявки, решения и действия в ленте удалятся, стенд вернётся к начальным данным. Отменить сброс нельзя.</p>
      </ConfirmDialog>
    </div>
  );
}

/** Буква для аватара: первая буква названия в кавычках («Зерно» → З), иначе первая буква строки */
function initial(name?: string) {
  if (!name) return '•';
  return (name.match(/«(.)/)?.[1] ?? name[0]).toUpperCase();
}
