import { useEffect, useRef, type ReactNode } from 'react';
import { MascotLoader } from './MascotLoader';
import { useProducts } from '../domain/products';
import { useStore } from '../state/store';

/** Значка «предложение» в наборе Alfa нет — простой свой */
export function GiftIcon() {
  return (
    <svg width="24" height="24" viewBox="0 0 24 24" fill="currentColor" aria-hidden="true">
      <path d="M12 6a3 3 0 1 0-5.6 1.5H4a1 1 0 0 0-1 1V11h8V7.5h2V11h8V8.5a1 1 0 0 0-1-1h-2.4A3 3 0 1 0 12 6ZM4 13v7a1 1 0 0 0 1 1h6v-8H4Zm9 8h6a1 1 0 0 0 1-1v-7h-7v8Z" />
    </svg>
  );
}

/** Подпись пункта меню: полная в боковом меню, короткая — на телефоне, где меню становится строкой иконок */
export function NavLabel({ full, short }: { full: string; short: string }) {
  return (
    <>
      <span className="nav-full">{full}</span>
      <span className="nav-short">{short}</span>
    </>
  );
}

/** Кабинет и бэк-офис рисуются после загрузки каталога продуктов с сервера — копии каталога во фронте нет */
export function ProductsGate({ children }: { children: ReactNode }) {
  const products = useProducts();
  if (products.ready) return <>{children}</>;
  return (
    <main className="page">
      {products.error ? (
        <div className="card" role="alert">
          <p style={{ marginTop: 0 }}>Нет связи с сервером банка — каталог продуктов не загрузился.</p>
          <button type="button" className="link-btn" onClick={products.retry}>
            Повторить
          </button>
        </div>
      ) : (
        <MascotLoader title="Загружаем продукты банка" />
      )}
    </main>
  );
}

/** Ошибка API: закрывается кнопкой или сама через 8 секунд */
export function ErrorToast() {
  const { error, clearError } = useStore();
  // Таймер зависит только от текста ошибки: опрос заявок перерисовывает стор и не должен продлевать показ
  const clear = useRef(clearError);
  clear.current = clearError;
  useEffect(() => {
    if (!error) return;
    const t = window.setTimeout(() => clear.current(), 8000);
    return () => window.clearTimeout(t);
  }, [error]);
  if (!error) return null;
  return (
    <div className="toast" role="alert">
      {error}
      <button type="button" className="toast-close" onClick={clearError} aria-label="Закрыть сообщение">
        ×
      </button>
    </div>
  );
}
