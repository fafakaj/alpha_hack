import { StrictMode, Suspense } from 'react';
import { createRoot } from 'react-dom/client';
import { BrowserRouter } from 'react-router-dom';
import { BankApp } from './BankApp';
import { StoreProvider } from '../../shared/state/store';
import '../../styles.css';
import '../../cabinet.css';
import '../../loans.css';
import '../../motion.css';

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <BrowserRouter>
      <StoreProvider bankView>
        <Suspense fallback={<p role="status">Загрузка…</p>}><BankApp /></Suspense>
      </StoreProvider>
    </BrowserRouter>
  </StrictMode>,
);
