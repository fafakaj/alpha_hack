import { Link } from 'react-router-dom';

/** Знак продукта: красная плашка с «А» — отсылка к фирменному стилю, без использования логотипа банка */
export function Logo({ to = '/', inverted = false, subtitle = 'прототип для Альфа Хак 2026' }: { to?: string; inverted?: boolean; subtitle?: string }) {
  return (
    <Link to={to} className={`logo ${inverted ? 'inverted' : ''}`}>
      <span className="logo-mark">А</span>
      <span>
        Альфа Вовремя
        <small>{subtitle}</small>
      </span>
    </Link>
  );
}
