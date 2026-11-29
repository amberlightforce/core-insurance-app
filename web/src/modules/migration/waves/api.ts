import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';

import { apiRequest } from '../../../api/client';
import type { components as Mig } from '../../../api/generated/mig';

/**
 * Renewal-conversion waves (BO-MIG-07). The server selects the terms, holds those with data quality or mapping
 * problems, checks the count equation and the sign-off at close; the browser sends ids, a reason and the window.
 */
type Schemas = Mig['schemas'];

export type Wave = Schemas['Wave'];
export type WaveTerm = Schemas['WaveTerm'];
export type WavePlanRequest = Schemas['WavePlanRequest'];

export const termStates = [
  'PLANNED',
  'OFFERED',
  'CONVERTED',
  'EXCLUDED',
  'WITHDRAWN',
  'NOT_CONVERTED',
] as const;
export type TermState = (typeof termStates)[number];

const root = '/api/mig/v1';

export function useWave(waveId: string, state: string) {
  return useQuery({
    queryKey: ['mig', 'wave', waveId, state],
    queryFn: ({ signal }) =>
      apiRequest<Wave>(`${root}/waves/${encodeURIComponent(waveId)}`, {
        signal,
        query: { limit: 1000, ...(state ? { state } : {}) },
      }),
  });
}

export function planWave(body: WavePlanRequest, key: string) {
  return apiRequest<Wave>(`${root}/waves/plan`, { method: 'POST', body, idempotencyKey: key });
}

export type WaveCommand =
  | { action: 'convert'; body: { waveId: string; specId: string; batchName?: string } }
  | {
      action: 'adjust';
      body: { waveId: string; legacyKey: string; action: 'EXCLUDE' | 'WITHDRAW'; reason: string };
    }
  | { action: 'close'; body: { waveId: string } };

/** mig.Wave.convert / adjust / close. One Idempotency-Key per user action. */
export function useWaveCommand(waveId: string) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: ({ command, key }: { command: WaveCommand; key: string }) =>
      apiRequest<Wave>(`${root}/waves/${command.action}`, {
        method: 'POST',
        body: command.body,
        idempotencyKey: key,
      }),
    onSuccess: () => client.invalidateQueries({ queryKey: ['mig', 'wave', waveId] }),
  });
}

const recentKey = 'coreins.migration.recentWaves';
export interface RecentWave {
  waveId: string;
  name: string;
}

/** The API has no wave list: the screens remember the waves this browser planned or opened. */
export function readRecentWaves(): RecentWave[] {
  try {
    const parsed: unknown = JSON.parse(localStorage.getItem(recentKey) ?? '[]');
    return Array.isArray(parsed) ? (parsed as RecentWave[]).slice(0, 20) : [];
  } catch {
    return [];
  }
}

export function rememberWave(wave: RecentWave) {
  try {
    const next = [wave, ...readRecentWaves().filter((w) => w.waveId !== wave.waveId)].slice(0, 20);
    localStorage.setItem(recentKey, JSON.stringify(next));
  } catch {
    // Storage is a convenience only.
  }
}
