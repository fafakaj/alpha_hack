import '../../mascot.css';

/** Кадры Альфакота лежат в public/mascot: анимация — WebP с прозрачностью, still — кадр для prefers-reduced-motion */
const POSES = {
  /** Машет лапой: приветствие, пустые экраны */
  hello: { src: '/mascot/alfakot-hello-wave.webp', still: '/mascot/alfakot-hello.webp', ratio: 323 / 420 },
  /** Смотрит на секундомер: ждём ответ или решение */
  wait: { src: '/mascot/alfakot-wait.webp', still: '/mascot/alfakot-wait-still.webp', ratio: 253 / 220 },
  /** С мини-клавиатурой: задачи и заявки агента */
  keyboard: { src: '/mascot/alfakot-keyboard.webp', still: '/mascot/alfakot-keyboard-still.png', ratio: 398 / 582 },
  /** Машет лапкой и думает: разговор с ИИ-ассистентом */
  think: { src: '/mascot/alfakot-think.webp', still: '/mascot/alfakot-think-still.png', ratio: 440 / 640 },
  /** С лупой и листком: поиск и проверка заявок */
  inspect: { src: '/mascot/alfakot-inspect.webp', still: '/mascot/alfakot-inspect-still.png', ratio: 624 / 638 },
  /** Раскрывает лапки: загрузка */
  open: { src: '/mascot/alfakot-open.webp', still: '/mascot/alfakot-open-still.png', ratio: 582 / 618 },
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

/** Кот с конфетти при зачислении: через 5 секунд плавно исчезает вместе с подложкой */
export function MascotJump({ onComplete }: { onComplete(): void }) {
  if (window.matchMedia?.('(prefers-reduced-motion: reduce)').matches) return null;
  return (
    <div className="mascot-jump" aria-hidden="true" onAnimationEnd={(event) => {
      if (event.target === event.currentTarget && event.animationName === 'alfakotCelebrateOut') onComplete();
    }}>
      <img src="/mascot/alfakot-confetti.webp" alt="" width={1280} height={720} draggable={false} />
    </div>
  );
}
