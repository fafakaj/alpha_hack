// Иконки из дизайн-системы Альфы (@alfalab/icons-glyph) в фирменной форме «суперэллипс» вместо эмодзи.
import { SuperEllipse } from '@alfalab/core-components/icon-view/super-ellipse';
import { BoxMIcon } from '@alfalab/icons-glyph/BoxMIcon';
import { CarMIcon } from '@alfalab/icons-glyph/CarMIcon';
import { FactoryMIcon } from '@alfalab/icons-glyph/FactoryMIcon';
import { FlowerMIcon } from '@alfalab/icons-glyph/FlowerMIcon';
import { GearMIcon } from '@alfalab/icons-glyph/GearMIcon';
import { HourglassMIcon } from '@alfalab/icons-glyph/HourglassMIcon';
import { PaperBoxArrowRightMIcon } from '@alfalab/icons-glyph/PaperBoxArrowRightMIcon';
import { PfmCoffeCupMIcon } from '@alfalab/icons-glyph/PfmCoffeCupMIcon';
import { ShopMIcon } from '@alfalab/icons-glyph/ShopMIcon';
import { ToolsMIcon } from '@alfalab/icons-glyph/ToolsMIcon';
import type { ComponentType, SVGProps } from 'react';

export type GlyphIcon = ComponentType<SVGProps<SVGSVGElement>>;

/** Иконка в сером суперэллипсе, как в продуктах Альфы. tone: neutral — серый фон, accent — красный, inverted — для тёмных блоков */
export function IconTile({ icon: Icon, size = 48, tone = 'neutral' }: { icon: GlyphIcon; size?: 40 | 48 | 56 | 64; tone?: 'neutral' | 'white' | 'accent' | 'positive' | 'attention' | 'inverted' }) {
  const colors = {
    neutral: ['var(--color-light-neutral-translucent-100, rgba(19, 19, 73, 0.05))', 'var(--text)'],
    white: ['#fff', '#0b0b0c'],
    accent: ['rgba(239, 49, 36, 0.1)', 'var(--accent)'],
    positive: ['rgba(12, 196, 77, 0.12)', '#0a9a3c'],
    attention: ['rgba(250, 147, 19, 0.14)', '#c46d00'],
    inverted: ['rgba(255, 255, 255, 0.1)', '#fff'],
  }[tone];
  return (
    <span className="icon-tile" style={{ color: colors[1] }}>
      <SuperEllipse size={size} backgroundColor={colors[0]}>
        <Icon aria-hidden={true} />
      </SuperEllipse>
    </span>
  );
}

const COMPANY_ICON: Record<string, GlyphIcon> = {
  coffee: PfmCoffeCupMIcon,
  logistics: PaperBoxArrowRightMIcon,
  construction: ToolsMIcon,
  retail: FlowerMIcon,
  factory: FactoryMIcon,
};

/** Иконка компании-персоны по отрасли */
export function CompanyIcon({ personaId, size = 40, tone }: { personaId: string; size?: 40 | 48 | 56 | 64; tone?: 'neutral' | 'white' | 'inverted' }) {
  return <IconTile icon={COMPANY_ICON[personaId] ?? ShopMIcon} size={size} tone={tone} />;
}

export const PURPOSE_ICON: Record<string, GlyphIcon> = {
  CASH_GAP: HourglassMIcon,
  INVENTORY: BoxMIcon,
  EQUIPMENT: GearMIcon,
  NEW_LOCATION: ShopMIcon,
  VEHICLE: CarMIcon,
  REAL_ESTATE: FactoryMIcon,
};
