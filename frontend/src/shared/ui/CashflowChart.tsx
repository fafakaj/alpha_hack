import { useEffect, useMemo, useRef, useState } from 'react';
import { lowestPoint, type CashflowForecast, type DayPoint } from '../domain/cashflow';
import { formatRubShort } from '../domain/money';

const W = 460;
const H = 240;
/** Подписи на экране не мельче 12 px при любой ширине графика */
const MIN_FONT_PX = 12;

const dayMonth = (d: Date) => d.toLocaleDateString('ru-RU', { day: 'numeric', month: 'long' });

/** Текст подсказки дня — и во всплывающей подсказке, и для скринридера */
function dayText(p: DayPoint): string {
  const payments = p.outflows.map((o) => (o.amount ? `${o.name}: −${formatRubShort(o.amount)}` : o.name)).join(', ');
  return `${dayMonth(p.date)}, ${p.forecast ? 'прогноз' : 'факт'}: остаток ${formatRubShort(p.balance)}${payments ? `. ${payments}` : ''}`;
}

/**
 * Остаток на счёте: факт 60 дней (сплошная) + прогноз 60 дней (пунктир), зона ниже нуля подсвечена.
 * День выбирают мышью, касанием или стрелками с клавиатуры (график — ползунок по дням).
 */
export function CashflowChart({ data }: { data: CashflowForecast }) {
  if (!data.history.length && !data.forecast.length) return <p>Данных об остатке пока нет</p>;
  return <BalancePlot data={data} />;
}

function BalancePlot({ data }: { data: CashflowForecast }) {
  const points = useMemo(() => [...data.history, ...data.forecast], [data]);
  const [selected, setHover] = useState<number | null>(null);
  const hover = selected === null ? null : Math.min(selected, points.length - 1);
  const svgRef = useRef<SVGSVGElement>(null);
  const wrapRef = useRef<HTMLDivElement>(null);
  const [width, setWidth] = useState(W);

  // SVG тянется на ширину карточки: размер шрифта во viewBox считаем от реальной ширины
  useEffect(() => {
    const el = wrapRef.current;
    if (!el) return;
    const ro = new ResizeObserver(([entry]) => setWidth(entry.contentRect.width || W));
    ro.observe(el);
    return () => ro.disconnect();
  }, []);
  const fs = Math.max(11, (MIN_FONT_PX * W) / width);
  const PAD = { top: fs + 10, right: 8, bottom: fs + 12, left: fs * 5.4 };

  const values = points.map((p) => p.balance);
  const min = Math.min(0, ...values);
  const max = Math.max(...values);
  const span = max - min || 1;
  const x = (i: number) => PAD.left + (i / Math.max(1, points.length - 1)) * (W - PAD.left - PAD.right);
  const y = (v: number) => PAD.top + (1 - (v - min) / span) * (H - PAD.top - PAD.bottom);
  const todayIdx = Math.max(0, data.history.length - 1);
  const zeroY = y(0);
  // Минимум прогноза подписан на графике: та же точка API, что цифра в шапке главной
  const low = lowestPoint(data);
  const lowIdx = low ? points.indexOf(low) : -1;
  const lowLabel = low ? `минимум прогноза ${formatRubShort(low.balance)} · ${low.date.toLocaleDateString('ru-RU', { day: 'numeric', month: 'short' })}` : '';

  const path = (from: number, to: number) =>
    points
      .slice(from, to + 1)
      .map((p, k) => `${k === 0 ? 'M' : 'L'}${x(from + k).toFixed(1)},${y(p.balance).toFixed(1)}`)
      .join(' ');

  const ticks = niceTicks(min, max);
  const monthMarks = points.map((p, i) => ({ p, i })).filter(({ p }) => p.date.getDate() === 1);

  const pick = (clientX: number) => {
    const rect = svgRef.current?.getBoundingClientRect();
    if (!rect) return;
    const px = ((clientX - rect.left) / rect.width) * W;
    const i = Math.round(((px - PAD.left) / (W - PAD.left - PAD.right)) * (points.length - 1));
    setHover(Math.max(0, Math.min(points.length - 1, i)));
  };

  const onKey = (e: React.KeyboardEvent) => {
    const step = { ArrowLeft: -1, ArrowRight: 1, ArrowDown: -1, ArrowUp: 1, PageDown: -7, PageUp: 7 }[e.key];
    const current = hover ?? todayIdx;
    let next: number | null = null;
    if (step !== undefined) next = current + step;
    else if (e.key === 'Home') next = 0;
    else if (e.key === 'End') next = points.length - 1;
    else if (e.key === 'Escape') {
      setHover(null);
      return;
    }
    if (next === null) return;
    e.preventDefault();
    setHover(Math.max(0, Math.min(points.length - 1, next)));
  };

  const hp: DayPoint | null = hover !== null ? points[hover] : null;
  const label = (props: React.SVGProps<SVGTextElement>, text: string) => (
    <text fontSize={fs} fill="var(--text-3)" {...props}>
      {text}
    </text>
  );

  return (
    <div className="chart" ref={wrapRef}>
      <svg
        ref={svgRef}
        viewBox={`0 0 ${W} ${H}`}
        tabIndex={0}
        role="slider"
        aria-label={`Остаток на счёте. Дней с фактом: ${data.history.length}, дней прогноза: ${data.forecast.length}${low ? `, ${lowLabel}` : ''}. Стрелки выбирают день`}
        aria-valuemin={0}
        aria-valuemax={points.length - 1}
        aria-valuenow={hover ?? todayIdx}
        aria-valuetext={dayText(points[hover ?? todayIdx])}
        onPointerMove={(e) => pick(e.clientX)}
        onPointerDown={(e) => pick(e.clientX)}
        onPointerLeave={(e) => e.pointerType === 'mouse' && setHover(null)}
        onKeyDown={onKey}
        onFocus={() => setHover((h) => h ?? todayIdx)}
        onBlur={() => setHover(null)}
      >
        <defs>
          <clipPath id="below-zero">
            <rect x={0} y={zeroY} width={W} height={H - zeroY} />
          </clipPath>
        </defs>
        {label({ x: 2, y: fs }, 'остаток, ₽')}
        {ticks.map((t) => (
          <g key={t}>
            <line x1={PAD.left} x2={W - PAD.right} y1={y(t)} y2={y(t)} stroke="var(--line)" strokeWidth={t === 0 ? 1.5 : 1} />
            {label({ x: PAD.left - 6, y: y(t) + fs * 0.35, textAnchor: 'end' }, formatRubShort(t).replace(' ₽', ''))}
          </g>
        ))}
        {monthMarks.map(({ p, i }) => (
          <g key={i}>{label({ x: x(i), y: H - 4, textAnchor: 'middle' }, p.date.toLocaleDateString('ru-RU', { month: 'short' }))}</g>
        ))}
        {/* зона прогноза */}
        <rect x={x(todayIdx)} y={PAD.top} width={W - PAD.right - x(todayIdx)} height={H - PAD.top - PAD.bottom} fill="var(--chip)" opacity={0.6} />
        {label({ x: x(todayIdx) + 6, y: PAD.top + fs }, 'прогноз')}
        <line x1={x(todayIdx)} x2={x(todayIdx)} y1={PAD.top} y2={H - PAD.bottom} stroke="var(--text-3)" strokeDasharray="2 3" />
        {/* линии: факт и прогноз */}
        <path d={path(0, todayIdx)} fill="none" stroke="var(--text)" strokeWidth={2} strokeLinejoin="round" />
        <path d={path(todayIdx, points.length - 1)} fill="none" stroke="var(--text)" strokeWidth={2} strokeDasharray="5 4" strokeLinejoin="round" />
        {/* та же линия, но красная ниже нуля */}
        <g clipPath="url(#below-zero)">
          <path d={path(todayIdx, points.length - 1)} fill="none" stroke="var(--accent)" strokeWidth={2.5} strokeDasharray="5 4" />
        </g>
        {data.gap && (
          <g>
            <circle cx={x(todayIdx + data.gap.daysAhead)} cy={zeroY} r={5} fill="var(--accent)" stroke="var(--surface)" strokeWidth={2} />
            <text x={x(todayIdx + data.gap.daysAhead)} y={zeroY - 10} textAnchor="middle" fontSize={fs} fontWeight={600} fill="var(--accent-text)" stroke="var(--surface)" strokeWidth={3} paintOrder="stroke">
              в минус
            </text>
          </g>
        )}
        {low && lowIdx >= 0 && (
          <g>
            <circle cx={x(lowIdx)} cy={y(low.balance)} r={4.5} fill={low.balance < 0 ? 'var(--accent)' : 'var(--text)'} stroke="var(--surface)" strokeWidth={2} />
            <text
              x={Math.min(x(lowIdx), W - PAD.right - 2)}
              y={y(low.balance) + (y(low.balance) + fs + 8 < H - PAD.bottom ? fs + 4 : -10)}
              textAnchor={x(lowIdx) > W * 0.75 ? 'end' : 'middle'}
              fontSize={fs}
              fontWeight={600}
              fill={low.balance < 0 ? 'var(--accent-text)' : 'var(--text)'}
              stroke="var(--surface)"
              strokeWidth={3}
              paintOrder="stroke"
            >
              {formatRubShort(low.balance)}
            </text>
          </g>
        )}
        {hp && hover !== null && (
          <g pointerEvents="none">
            <line x1={x(hover)} x2={x(hover)} y1={PAD.top} y2={H - PAD.bottom} stroke="var(--text-3)" />
            <circle cx={x(hover)} cy={y(hp.balance)} r={4} fill={hp.balance < 0 ? 'var(--accent)' : 'var(--text)'} stroke="var(--surface)" strokeWidth={2} />
          </g>
        )}
        <rect x={PAD.left} y={0} width={W - PAD.left - PAD.right} height={H} fill="transparent" />
      </svg>
      {low && (
        <p className="chart-low">
          Минимум прогноза: <b className={low.balance < 0 ? 'neg' : undefined}>{formatRubShort(low.balance)}</b>, {dayMonth(low.date)}
        </p>
      )}
      {hp && hover !== null && (
        <div className="tip" aria-hidden="true" style={{ left: `${Math.min(80, Math.max(20, (x(hover) / W) * 100))}%`, top: `${(y(hp.balance) / H) * 100}%` }}>
          <b>{dayMonth(hp.date)}</b> · {hp.forecast ? 'прогноз' : 'факт'}
          <br />
          Остаток: {formatRubShort(hp.balance)}
          {hp.outflows.length > 0 && (
            <>
              <br />
              {hp.outflows.map((o) => (o.amount ? `${o.name}: −${formatRubShort(o.amount)}` : o.name)).join(', ')}
            </>
          )}
        </div>
      )}
    </div>
  );
}

function niceTicks(min: number, max: number): number[] {
  if (min === max) return [min];
  const raw = (max - min) / 4;
  const pow = Math.pow(10, Math.floor(Math.log10(raw)));
  const step = [1, 2, 2.5, 5, 10].map((m) => m * pow).find((s) => s >= raw) ?? raw;
  const ticks: number[] = [];
  for (let t = Math.ceil(min / step) * step; t <= max; t += step) ticks.push(Math.round(t));
  if (!ticks.includes(0)) ticks.push(0);
  return ticks;
}
