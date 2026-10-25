import { SliderInput, type SliderInputProps } from '@alfalab/core-components/slider-input';
import { useEffect, useRef } from 'react';

/**
 * SliderInput из @alfalab с подписанной ручкой: noUiSlider внутри рисует role="slider" без имени, и скринридер читает
 * «ползунок» без смысла. Ручка получает ту же подпись, что поле, и значение с единицей измерения.
 */
export function LabeledSlider(props: SliderInputProps & { label: string; valueText: string }) {
  const { valueText, ...rest } = props;
  const ref = useRef<HTMLDivElement>(null);
  useEffect(() => {
    const handle = ref.current?.querySelector('.noUi-handle');
    handle?.setAttribute('aria-label', props.label);
    handle?.setAttribute('aria-valuetext', valueText);
  });
  return (
    <div ref={ref}>
      <SliderInput {...rest} />
    </div>
  );
}
