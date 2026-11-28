import { SliderInput, type SliderInputProps } from '@alfalab/core-components/slider-input';
import { useEffect, useMemo, useRef, type ChangeEvent, type KeyboardEvent } from 'react';

type Props = Omit<SliderInputProps, 'onChange'> & {
  label: string;
  valueText: string;
  money?: boolean;
  onValueChange(value: number | string): void;
};

const directions: Record<string, number> = { ArrowRight: 1, ArrowUp: 1, ArrowLeft: -1, ArrowDown: -1, PageUp: 10, PageDown: -10 };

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
  const keyboard = (event: KeyboardEvent<HTMLDivElement>) => {
    if (!money || !(event.target instanceof HTMLElement) || !event.target.closest('[role="slider"]')) return;
    const delta = directions[event.key];
    if (delta === undefined) return;
    event.preventDefault();
    event.stopPropagation();
    const next = thumb + delta * (rest.step ?? 1);
    onValueChange(Math.min(max, Math.max(min, Math.round(next * 100) / 100)));
  };
  return <div ref={ref} onKeyDownCapture={keyboard}>
    <SliderInput {...rest} sliderValue={thumb} range={range} step={money ? 0.01 : rest.step}
      onSliderChange={({ value }) => onValueChange(value)}
      customInputProps={{ inputMode: money ? 'decimal' : 'numeric', pattern: undefined,
        onChange: (event: ChangeEvent<HTMLInputElement>) => onValueChange(event.currentTarget.value) }} />
  </div>;
}
