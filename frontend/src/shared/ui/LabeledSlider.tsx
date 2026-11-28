import { SliderInput, type SliderInputProps } from '@alfalab/core-components/slider-input';
import { useEffect, useMemo, useRef, type ChangeEvent, type FocusEvent, type KeyboardEvent } from 'react';
import { formatRub } from '../domain/money';
import { LimitHintView, limitBreach, limitText, useLimitHint } from './LimitHint';

type Props = Omit<SliderInputProps, 'onChange'> & {
  label: string;
  valueText: string;
  money?: boolean;
  onValueChange(value: number | string): void;
};

export function LabeledSlider({ valueText, money = false, onValueChange, ...rest }: Props) {
  const min = rest.min ?? 0;
  const max = rest.max ?? 100;
  const range = useMemo(() => ({ min, max }), [min, max]);
  const previous = useRef({ min, max, value: rest.sliderValue ?? min });
  const thumb = rest.sliderValue ?? (previous.current.min === min && previous.current.max === max ? previous.current.value : min);
  const ref = useRef<HTMLDivElement>(null);
  const { hint, show } = useLimitHint();
  const unit = typeof rest.rightAddons === 'string' ? rest.rightAddons : '';
  const format = (n: number) => (money ? formatRub(n) : `${n.toLocaleString('ru-RU')}${unit ? ' ' + unit : ''}`);
  // Ввод за границей шкалы: больше максимума — сразу максимум, меньше минимума — минимум, когда клиент закончил ввод
  function limit(raw: string, phase: 'input' | 'commit') {
    const hit = limitBreach(raw, min, max, phase);
    if (!hit) return false;
    onValueChange(hit.value);
    show(hit.side, limitText(hit.side, format(hit.value)));
    return true;
  }
  useEffect(() => {
    previous.current = { min, max, value: thumb };
    const handle = ref.current?.querySelector('.noUi-handle');
    handle?.setAttribute('aria-label', rest.label);
    handle?.setAttribute('aria-valuenow', String(thumb));
    handle?.setAttribute('aria-valuetext', rest.sliderValue === undefined ? String(thumb) : valueText);
  });
  return <div ref={ref} className="limit-field">
    <SliderInput {...rest} sliderValue={thumb} range={range}
      onSliderChange={({ value }) => onValueChange(value)}
      customInputProps={{ inputMode: money ? 'decimal' : 'numeric', pattern: undefined,
        onChange: (event: ChangeEvent<HTMLInputElement>) => {
          if (!limit(event.currentTarget.value, 'input')) onValueChange(event.currentTarget.value);
        },
        onBlur: (event: FocusEvent<HTMLInputElement>) => void limit(event.currentTarget.value, 'commit'),
        onKeyDown: (event: KeyboardEvent<HTMLInputElement>) => {
          if (event.key === 'Enter') limit(event.currentTarget.value, 'commit');
        } }} />
    <LimitHintView hint={hint} />
  </div>;
}
