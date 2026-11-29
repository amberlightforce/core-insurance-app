import { useSyncExternalStore } from 'react';

/** A shared half-minute clock for the live countdowns; render stays pure. Pass a fixed `now` in tests. */
const TICK = 30_000;

let current = Date.now();
const listeners = new Set<() => void>();
let timer: ReturnType<typeof setInterval> | null = null;

function subscribe(listener: () => void): () => void {
  listeners.add(listener);
  if (timer === null) {
    current = Date.now();
    timer = setInterval(() => {
      current = Date.now();
      for (const l of listeners) l();
    }, TICK);
  }
  return () => {
    listeners.delete(listener);
    if (listeners.size === 0 && timer !== null) {
      clearInterval(timer);
      timer = null;
    }
  };
}

function snapshot(): number {
  if (timer === null) current = Date.now();
  return current;
}

export function useNow(fixed?: number): number {
  const live = useSyncExternalStore(subscribe, snapshot, snapshot);
  return fixed ?? live;
}
