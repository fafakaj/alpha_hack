import { useMemo, useRef, useState } from 'react';
import type { CashflowForecast, DayPoint } from '../domain/cashflow';
import { formatRubShort } from '../domain/money';

const W = 460;
const H = 230;
const PAD = { top: 16, right: 8, bottom: 26, left: 56 };

/**
 * Остаток на счёте: факт 60 дней (сплошная) + прогноз 60 дней (пунктир), зона ниже нуля подсвечена.
 * Отмечены первый день в минусе и самый глубокий минус — та же цифра, что в шапке кабинета.
 * С клавиатуры: фокус на графике и стрелки влево/вправо.
 */
export function CashflowChart({ data }: { data: CashflowForecast }) {
  const points = useMemo(() => [...data.history, ...data.forecast], [data]);
  const [hover, setHover] = useState<number | null>(null);
  const svgRef = useRef<SVGSVGElement>(null);

  const values = points.map((p) => p.balance);
  const min = Math.min(0, ...values);
  const max = Math.max(...values);
  const span = max - min || 1;
  const x = (i: number) => PAD.left + (i / (points.length - 1)) * (W - PAD.left - PAD.right);
  const y = (v: number) => PAD.top + (1 - (v - min) / span) * (H - PAD.top - PAD.bottom);
  const todayIdx = data.history.length - 1;
  const zeroY = y(0);

  const path = (from: number, to: number) =>
    points
      .slice(from, to + 1)
      .map((p, k) => `${k === 0 ? 'M' : 'L'}${x(from + k).toFixed(1)},${y(p.balance).toFixed(1)}`)
      .join(' ');

  const ticks = niceTicks(min, max);
  const monthMarks = points
    .map((p, i) => ({ p, i }))
    .filter(({ p }) => p.date.getDate() === 1);

  const onMove = (e: React.MouseEvent<SVGSVGElement>) => {
    const rect = svgRef.current?.getBoundingClientRect();
    if (!rect) return;
    const px = ((e.clientX - rect.left) / rect.width) * W;
    const i = Math.round(((px - PAD.left) / (W - PAD.left - PAD.right)) * (points.length - 1));
    setHover(i >= 0 && i < points.length ? i : null);
  };

  const hp: DayPoint | null = hover !== null ? points[hover] : null;
  const troughIdx = data.gap ? points.findIndex((p) => p.forecast && p.date.getTime() === data.gap!.troughDate.getTime()) : -1;
  const summary = data.gap
    ? `Остаток на счёте: сегодня ${formatRubShort(data.history.at(-1)?.balance ?? 0)}, по прогнозу самый глубокий минус −${formatRubShort(data.gap.amount)} ${data.gap.troughDate.toLocaleDateString('ru-RU', { day: 'numeric', month: 'long' })}`
    : `Остаток на счёте: сегодня ${formatRubShort(data.history.at(-1)?.balance ?? 0)}, по прогнозу на 60 дней в минус не уходит`;

  const onKey = (e: React.KeyboardEvent<SVGSVGElement>) => {
    if (e.key !== 'ArrowLeft' && e.key !== 'ArrowRight') return;
    e.preventDefault();
    const step = e.key === 'ArrowRight' ? 1 : -1;
    setHover((h) => Math.min(points.length - 1, Math.max(0, (h ?? todayIdx) + step)));
  };

  return (
    <div className="chart">
      <svg
        ref={svgRef}
        viewBox={`0 0 ${W} ${H}`}
        role="img"
        tabIndex={0}
        aria-label={`${summary}. Стрелками влево и вправо можно посмотреть отдельные дни`}
        onMouseMove={onMove}
        onMouseLeave={() => setHover(null)}
        onKeyDown={onKey}
        onBlur={() => setHover(null)}
      >
        <defs>
          <clipPath id="below-zero">
            <rect x={0} y={zeroY} width={W} height={H - zeroY} />
          </clipPath>
        </defs>
        {ticks.map((t) => (
          <g key={t}>
            <line x1={PAD.left} x2={W - PAD.right} y1={y(t)} y2={y(t)} stroke="var(--line)" strokeWidth={t === 0 ? 1.5 : 1} />
            <text x={PAD.left - 8} y={y(t) + 4} textAnchor="end" fontSize={12} fill="var(--text-2)">
              {formatRubShort(t).replace(' ₽', '')}
            </text>
          </g>
        ))}
        {monthMarks.map(({ p, i }) => (
          <text key={i} x={x(i)} y={H - 8} textAnchor="middle" fontSize={12} fill="var(--text-2)">
            {p.date.toLocaleDateString('ru-RU', { month: 'short' })}
          </text>
        ))}
        {/* зона прогноза */}
        <rect x={x(todayIdx)} y={PAD.top} width={W - PAD.right - x(todayIdx)} height={H - PAD.top - PAD.bottom} fill="var(--chip)" opacity={0.6} />
        <text x={x(todayIdx) + 6} y={PAD.top + 12} fontSize={11} fill="var(--text-3)">
          прогноз
        </text>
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
            <text x={x(todayIdx + data.gap.daysAhead)} y={zeroY - 10} textAnchor="middle" fontSize={12} fontWeight={600} fill="var(--accent)">
              разрыв
            </text>
          </g>
        )}
        {troughIdx >= 0 && data.gap && (
          <g>
            <circle cx={x(troughIdx)} cy={y(-data.gap.amount)} r={5} fill="var(--surface)" stroke="var(--accent)" strokeWidth={2.5} />
            <text
              x={Math.min(x(troughIdx), W - PAD.right - 4)}
              y={Math.min(y(-data.gap.amount) + 18, H - PAD.bottom - 4)}
              textAnchor={x(troughIdx) > W - 90 ? 'end' : 'middle'}
              fontSize={12}
              fontWeight={700}
              fill="var(--accent)"
            >
              минимум −{formatRubShort(data.gap.amount)}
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
      {hp && hover !== null && (
        <div className="tip" style={{ left: `${(x(hover) / W) * 100}%`, top: `${(y(hp.balance) / H) * 100}%` }}>
          <b>{hp.date.toLocaleDateString('ru-RU', { day: 'numeric', month: 'long' })}</b> · {hp.forecast ? 'прогноз' : 'факт'}
          <br />
          Остаток: {formatRubShort(hp.balance)}
          {hp.payments.length > 0 && (
            <>
              <br />
              {hp.payments.join(', ')}
            </>
          )}
        </div>
      )}
    </div>
  );
}

function niceTicks(min: number, max: number): number[] {
  const raw = (max - min) / 4;
  const pow = Math.pow(10, Math.floor(Math.log10(raw)));
  const step = [1, 2, 2.5, 5, 10].map((m) => m * pow).find((s) => s >= raw) ?? raw;
  const ticks: number[] = [];
  for (let t = Math.ceil(min / step) * step; t <= max; t += step) ticks.push(Math.round(t));
  if (!ticks.includes(0)) ticks.push(0);
  return ticks;
}
