import { useEffect, useId, useRef, useState } from 'react';
import '../../mascot.css';

/** Один проход с остановкой на последнем кадре; новый проход после возвращения в область видимости. */
export function AgentHeroMascot() {
  const ref = useRef<HTMLPictureElement>(null);
  const instance = useId();
  const [playback, setPlayback] = useState(0);

  useEffect(() => {
    if (!ref.current || typeof IntersectionObserver === 'undefined') return;
    let wasVisible = false;
    const observer = new IntersectionObserver(([entry]) => {
      const visible = entry.isIntersecting;
      if (visible && !wasVisible) setPlayback((n) => n + 1);
      wasVisible = visible;
    });
    observer.observe(ref.current);
    return () => observer.disconnect();
  }, []);

  return (
    <picture ref={ref} className="mascot agent-hero-cat" aria-hidden="true">
      <source media="(prefers-reduced-motion: reduce)" srcSet="/mascot/alfakot-keyboard-still.png" />
      <img key={playback} src={`/mascot/alfakot-keyboard-once.webp?play=${encodeURIComponent(instance)}-${playback}`}
        alt="" width={103} height={150} draggable={false} />
    </picture>
  );
}
