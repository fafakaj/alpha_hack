// @vitest-environment jsdom
import { act, cleanup, render } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { AgentHeroMascot } from '../src/apps/agent/AgentHeroMascot';

afterEach(() => { cleanup(); vi.unstubAllGlobals(); });

it('Кот повторяет один проход только при возвращении в область видимости', () => {
  let visibility!: (entries: { isIntersecting: boolean }[]) => void;
  const disconnect = vi.fn();
  vi.stubGlobal('IntersectionObserver', class {
    constructor(callback: typeof visibility) { visibility = callback; }
    observe() {}
    disconnect = disconnect;
  });
  const view = render(<AgentHeroMascot />);
  const image = () => view.container.querySelector('img')!;
  act(() => visibility([{ isIntersecting: true }]));
  const first = image();
  act(() => visibility([{ isIntersecting: true }]));
  expect(image()).toBe(first);
  act(() => visibility([{ isIntersecting: false }]));
  expect(image()).toBe(first);
  act(() => visibility([{ isIntersecting: true }]));
  expect(image()).not.toBe(first);
  expect(image().src).not.toBe(first.src);
  expect(view.container.querySelector('source')?.media).toBe('(prefers-reduced-motion: reduce)');
  view.unmount();
  expect(disconnect).toHaveBeenCalledOnce();
});
