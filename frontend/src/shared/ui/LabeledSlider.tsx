import { SliderInput, type SliderInputProps } from '@alfalab/core-components/slider-input';
import { useEffect, useMemo, useRef, type ChangeEvent } from 'react';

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
  useEffect(() => {
    previous.current = { min, max, value: thumb };
    const handle = ref.current?.querySelector('.noUi-handle');
    handle?.setAttribute('aria-label', rest.label);
    handle?.setAttribute('aria-valuenow', String(thumb));
    handle?.setAttribute('aria-valuetext', rest.sliderValue === undefined ? String(thumb) : valueText);
  });
  return <div ref={ref}>
    <SliderInput {...rest} sliderValue={thumb} range={range}
      onSliderChange={({ value }) => onValueChange(value)}
      customInputProps={{ inputMode: money ? 'decimal' : 'numeric', pattern: undefined,
        onChange: (event: ChangeEvent<HTMLInputElement>) => onValueChange(event.currentTarget.value) }} />
  </div>;
}
