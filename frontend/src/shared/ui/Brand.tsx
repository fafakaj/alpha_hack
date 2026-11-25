import { AlfaBankLogoMIcon } from '@alfalab/icons-logotype/AlfaBankLogoMIcon';

/** Знак Альфа-Банка из дизайн-системы (@alfalab/icons-logotype, MIT) и название продукта */
export function Logo({ to = '/', inverted = false, subtitle = 'для бизнеса' }: { to?: string; inverted?: boolean; subtitle?: string }) {
  return (
    <a href={to} className={`logo ${inverted ? 'inverted' : ''}`}>
      <AlfaBankLogoMIcon className="logo-mark" width={32} height={32} aria-hidden={true} />
      <span>
        Альфа Вовремя
        <small>{subtitle}</small>
      </span>
    </a>
  );
}
