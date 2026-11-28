import { Component, type ReactNode } from 'react';

/**
 * Ошибка одной страницы не должна гасить весь кабинет: без границы React размонтирует приложение
 * и клиент видит пустой экран, а меню и «Назад» перестают работать. Сбрасывается сменой key (переходом).
 */
export class PageErrorBoundary extends Component<{ children: ReactNode }, { error: Error | null }> {
  state: { error: Error | null } = { error: null };

  static getDerivedStateFromError(error: Error) {
    return { error };
  }

  componentDidCatch(error: Error) {
    console.error('Ошибка страницы', error);
  }

  render() {
    if (!this.state.error) return this.props.children;
    return (
      <main className="page" role="alert">
        <h1>Страница не открылась</h1>
        <p className="muted">Что-то пошло не так при показе этой страницы. Данные не потеряны — попробуйте ещё раз или вернитесь на главную.</p>
        <p>
          <button type="button" className="link-btn" onClick={() => window.location.reload()}>
            Обновить страницу
          </button>{' '}
          · <a href="/app/">На главную</a>
        </p>
      </main>
    );
  }
}
