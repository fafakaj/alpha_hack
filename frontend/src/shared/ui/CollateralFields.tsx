import { AmountInput } from '@alfalab/core-components/amount-input';
import { Radio } from '@alfalab/core-components/radio';
import { RadioGroup } from '@alfalab/core-components/radio-group';
import { COLLATERAL_LABEL, type CollateralType } from '../domain/types';

export interface PledgeDraft {
  type?: CollateralType;
  value?: number;
}

const LTV_HINT: Record<CollateralType, string> = {
  REAL_ESTATE: 'до 70% оценки',
  EQUIPMENT: 'до 50% оценки',
};

/** Вид залога и его оценочная стоимость: без них сервер не примет заявку с залогом (лимит под залог — доля оценки) */
export function CollateralFields({ value, onChange, maxByCollateral }: { value: PledgeDraft; onChange(next: PledgeDraft): void; maxByCollateral?: string }) {
  return (
    <div className="collateral-fields">
      <RadioGroup
        label="Вид залога"
        direction="horizontal"
        name="collateral-type"
        value={value.type ?? null}
        onChange={(_, { value: type }) => onChange({ ...value, type: type as CollateralType })}
      >
        {(Object.keys(COLLATERAL_LABEL) as CollateralType[]).map((t) => (
          <Radio key={t} value={t} label={`${COLLATERAL_LABEL[t]} · ${LTV_HINT[t]}`} size={24} />
        ))}
      </RadioGroup>
      <AmountInput
        block
        size={56}
        label="Оценочная стоимость залога"
        suffix="₽"
        minority={1}
        integersOnly={true}
        positiveOnly={true}
        value={value.value ?? null}
        onChange={(_, { value: v }) => onChange({ ...value, value: v ?? undefined })}
        hint={maxByCollateral ?? 'По отчёту оценщика или договору покупки — банк проверит её на этапе сделки'}
      />
    </div>
  );
}

/** Черновик залога заполнен целиком: вид и стоимость больше нуля */
export function completePledge(d: PledgeDraft): { type: CollateralType; value: number } | undefined {
  return d.type && d.value && Number.isFinite(d.value) && d.value > 0 ? { type: d.type, value: d.value } : undefined;
}

/** Залог в ссылке из калькулятора в заявку: &ctype=REAL_ESTATE&cvalue=95000000 */
export function pledgeParams(p: { type: CollateralType; value: number } | undefined): string {
  return p ? `&ctype=${p.type}&cvalue=${p.value}` : '';
}

export function pledgeFromParams(params: URLSearchParams): PledgeDraft | undefined {
  const type = params.get('ctype');
  const value = Number(params.get('cvalue'));
  return type === 'REAL_ESTATE' || type === 'EQUIPMENT' ? { type, value: Number.isFinite(value) && value > 0 ? value : undefined } : undefined;
}
