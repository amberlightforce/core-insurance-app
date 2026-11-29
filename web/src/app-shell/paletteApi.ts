import { useEffect } from 'react';
import { useQuery } from '@tanstack/react-query';

import { apiRequest } from '../api/client';
import type { components } from '../api/generated/wrk';
import type { PaletteScope } from '../design-system/components/CommandPalette';

const wrk = '/api/wrk/v1';

type Schemas = components['schemas'];
export type PaletteEntry = Schemas['PaletteQueryItem'];

/** A recent item as WRK sends it: the object reference and a business number, never a name (BO-WRK-14). */
export interface RecentEntry {
  objectRef: string;
  label?: string | null;
  viewedAt?: string;
}

/** One hit of `search/global`: display title, business number and status only. */
export interface SearchHit {
  id: string;
  title: string;
  subtitle?: string | null;
  status?: string | null;
  objectRef: string;
}

export interface SearchGroup {
  kind: string;
  module: string;
  available: boolean;
  hasMore: boolean;
  items: SearchHit[];
}

const asArray = <T>(value: unknown): T[] => (Array.isArray(value) ? (value as T[]) : []);

/** Role-filtered commands and navigation (`palette/query`); loaded while the palette is open. */
export function usePaletteEntries(enabled: boolean) {
  return useQuery({
    queryKey: ['wrk', 'palette'],
    enabled,
    staleTime: 5 * 60_000,
    retry: false,
    queryFn: async () => {
      const page = await apiRequest<Schemas['PaletteQueryPage']>(`${wrk}/palette/query`, {
        query: { limit: 100 },
      });
      return asArray<PaletteEntry>(page.items);
    },
  });
}

/** The caller's recently viewed objects (`recent-items`); reloaded whenever the palette opens. */
export function useRecentEntries(enabled: boolean) {
  return useQuery({
    queryKey: ['wrk', 'recent-items'],
    enabled,
    staleTime: 0,
    retry: false,
    queryFn: async () => {
      const res = await apiRequest<Schemas['RecentItemListResponse']>(`${wrk}/recent-items`);
      return asArray<RecentEntry>(res.groupedResults);
    },
  });
}

/** Source kinds to ask for a palette scope chip; none means every source. */
export function contextFor(scope: PaletteScope | null): string | undefined {
  switch (scope) {
    case 'policy':
      return 'POLICY,QUOTE';
    case 'claim':
      return 'CLAIM';
    case 'customer':
      return 'PARTY';
    default:
      return undefined;
  }
}

/** Global search (`search/global`, POST so the text stays out of URLs); 2 characters or more. */
export async function searchGlobal(
  query: string,
  scope: PaletteScope | null,
  signal?: AbortSignal,
): Promise<SearchGroup[]> {
  const context = contextFor(scope);
  const res = await apiRequest<Schemas['SearchGlobalResponse']>(`${wrk}/search/global`, {
    method: 'POST',
    body: { query: query.trim(), limitPerSource: 5, ...(context ? { context } : {}) },
    ...(signal ? { signal } : {}),
  });
  return asArray<SearchGroup>(res.groupedResults);
}

/** Route of an object reference (`MOD/Type/id`), or null when the object has no page yet. */
export function routeForObject(objectRef: string): string | null {
  const [module, type, id] = objectRef.split('/');
  if (!module || !type || !id) return null;
  const encoded = encodeURIComponent(id);
  switch (`${module}/${type}`) {
    case 'PTY/Party':
      return `/parties/${encoded}`;
    case 'POL/Policy':
      return `/policies/${encoded}`;
    case 'POL/Job':
      return `/policies/quotes/${encoded}`;
    case 'CLM/Claim':
      return `/claims/${encoded}`;
    case 'DOC/Document':
      return `/documents/${encoded}`;
    case 'WRK/Activity':
      return `/work/tasks/${encoded}`;
    default:
      return null;
  }
}

/**
 * Tells WRK the caller opened an object (upsert per user and object). Fire and forget: a failure, or a role without the
 * permission, must never disturb the page. Only the object reference and a business number are sent.
 */
export function useRecordRecentItem(objectRef: string, label?: string): void {
  useEffect(() => {
    if (!objectRef) return;
    apiRequest(`${wrk}/recent-items/record`, {
      method: 'POST',
      body: { objectRef, ...(label ? { label } : {}) },
      idempotencyKey: crypto.randomUUID(),
    }).catch(() => {
      // TODO(hardening): retry or queue when offline; recents are a convenience only.
    });
  }, [objectRef, label]);
}
