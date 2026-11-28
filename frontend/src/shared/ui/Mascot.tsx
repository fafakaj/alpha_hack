import '../../mascot.css';

/** Кадры Альфакота лежат в public/mascot: анимация — WebP с прозрачностью, still — кадр для prefers-reduced-motion */
const POSES = {
  /** Машет лапой: приветствие, пустые экраны */
  hello: { src: '/mascot/alfakot-hello-wave.webp', still: '/mascot/alfakot-hello.webp', ratio: 323 / 420 },
  /** Смотрит на секундомер: ждём ответ или решение */
  wait: { src: '/mascot/alfakot-wait.webp', still: '/mascot/alfakot-wait-still.webp', ratio: 253 / 220 },
  /** С мини-клавиатурой: задачи и заявки агента */
  keyboard: { src: '/mascot/alfakot-keyboard.webp', still: '/mascot/alfakot-keyboard-still.png', ratio: 398 / 582 },
} as const;

/** Декоративный маскот: смысл всегда есть в тексте рядом, поэтому скринридер его не читает */
export function Mascot({ pose, height, className = '' }: { pose: keyof typeof POSES; height: number; className?: string }) {
  const p = POSES[pose];
  return (
    <picture className={`mascot ${className}`} aria-hidden="true">
      <source media="(prefers-reduced-motion: reduce)" srcSet={p.still} />
      <img src={p.src} alt="" width={Math.round(height * p.ratio)} height={height} loading="lazy" draggable={false} />
    </picture>
  );
}

/** Круглая аватарка ассистента */
export function MascotFace({ size }: { size: number }) {
  return (
    <i className="mascot-face" style={{ width: size, height: size }} aria-hidden="true">
      <img src="/mascot/alfakot-face.webp" alt="" draggable={false} />
    </i>
  );
}

/** Прыжок с монетами — один раз, вместе с салютом, когда деньги зачислены */
export function MascotJump() {
  if (window.matchMedia?.('(prefers-reduced-motion: reduce)').matches) return null;
  return (
    <div className="mascot-jump" aria-hidden="true">
      <img src="/mascot/alfakot-jump.webp" alt="" width={467} height={300} />
    </div>
  );
}
