import {
  CircleSlash,
  FileText,
  History,
  Inbox,
  ShieldAlert,
  User,
  type LucideIcon,
} from 'lucide-react';
import { useCallback, useMemo } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';

import {
  CommandPalette,
  type PaletteItem,
  type PaletteScope,
} from '../design-system/components/CommandPalette';
import { moduleIcons } from '../design-system/icons';
import type { NavItem } from './navigation';
import {
  routeForObject,
  searchGlobal,
  usePaletteEntries,
  useRecentEntries,
  type SearchHit,
} from './paletteApi';

const kindIcons: Record<string, LucideIcon> = {
  PARTY: User,
  POLICY: FileText,
  QUOTE: FileText,
  CLAIM: ShieldAlert,
  DOCUMENT: FileText,
  ACTIVITY: Inbox,
  NOTE: FileText,
};

const kindOfScope: Record<string, 'policy' | 'claim' | 'customer'> = {
  POLICY: 'policy',
  QUOTE: 'policy',
  CLAIM: 'claim',
  PARTY: 'customer',
};

const recentIcons: Record<string, LucideIcon> = {
  'PTY/Party': User,
  'POL/Policy': FileText,
  'POL/Job': FileText,
  'CLM/Claim': ShieldAlert,
  'DOC/Document': FileText,
  'WRK/Activity': Inbox,
};

export interface AppPaletteProps {
  isOpen: boolean;
  onOpenChange: (isOpen: boolean) => void;
  navItems: NavItem[];
}

/**
 * The staff palette (BO-WRK-15): the top-bar search box and Ctrl/Cmd+K open the design-system palette, fed by WRK:
 * role-filtered navigation and commands (`palette/query`), recent objects (`recent-items`) and, as the user types,
 * records from every module (`search/global`). A source that cannot answer shows one notice instead of failing the
 * list. Hits carry titles and business numbers only; the object reference decides the page it opens.
 */
export function AppPalette({ isOpen, onOpenChange, navItems }: AppPaletteProps) {
  const { t } = useTranslation('shell');
  const navigate = useNavigate();
  const entries = usePaletteEntries(isOpen);
  const recents = useRecentEntries(isOpen);

  const go = useCallback(
    (to: string) => {
      void navigate(to);
    },
    [navigate],
  );

  const items = useMemo<PaletteItem[]>(() => {
    const local: PaletteItem[] = navItems.map((item) => ({
      id: `nav-${item.id}`,
      group: 'navigation',
      title: t(`nav.${item.id}`),
      icon: moduleIcons[item.icon ?? item.id],
      onAction: () => {
        go(item.to);
      },
    }));
    const localRoutes = new Set(navItems.map((item) => item.to));
    const remote: PaletteItem[] = (entries.data ?? [])
      .filter((e) => e.id && e.title && e.route && !localRoutes.has(e.route))
      .map((e) => ({
        id: `cmd-${e.id ?? ''}`,
        group: e.section === 'COMMAND' ? ('actions' as const) : ('navigation' as const),
        title: e.title ?? '',
        ...(e.module ? { subtitle: e.module } : {}),
        icon: e.section === 'COMMAND' ? CircleSlash : moduleIcons.home,
        onAction: () => {
          go(e.route ?? '/');
        },
      }));
    const recent: PaletteItem[] = (recents.data ?? []).flatMap((r) => {
      const route = routeForObject(r.objectRef);
      if (!route) return [];
      const type = r.objectRef.split('/').slice(0, 2).join('/');
      return [
        {
          id: `recent-${r.objectRef}`,
          group: 'recent' as const,
          title: r.label ?? t(`palette.types.${r.objectRef.split('/')[1] ?? 'Object'}`),
          subtitle: t(`palette.types.${r.objectRef.split('/')[1] ?? 'Object'}`),
          icon: recentIcons[type] ?? History,
          onAction: () => {
            go(route);
          },
        },
      ];
    });
    return [
      ...local,
      ...remote.filter((r) => r.group === 'navigation'),
      ...remote.filter((r) => r.group === 'actions'),
      ...recent,
    ];
  }, [navItems, entries.data, recents.data, t, go]);

  const onSearch = useCallback(
    async (query: string, scope: PaletteScope | null): Promise<PaletteItem[]> => {
      if (query.trim().length < 2 || scope === 'actions') return [];
      const groups = await searchGlobal(query, scope);
      const out: PaletteItem[] = [];
      for (const group of groups) {
        const kindLabel = t(`palette.kinds.${group.kind}`, { defaultValue: group.kind });
        if (!group.available) {
          out.push({
            id: `unavailable-${group.kind}`,
            group: 'records',
            title: t('palette.unavailable', { source: kindLabel }),
            icon: CircleSlash,
            keywords: [query],
            onAction: () => undefined,
          });
          continue;
        }
        const kind = kindOfScope[group.kind];
        for (const hit of group.items) out.push(toItem(hit, group.kind, kindLabel, kind, query));
      }
      return out;

      function toItem(
        hit: SearchHit,
        sourceKind: string,
        label: string,
        recordKind: PaletteItem['kind'],
        text: string,
      ): PaletteItem {
        const route = routeForObject(hit.objectRef);
        const subtitle = [label, hit.subtitle].filter(Boolean).join(' · ');
        return {
          id: `hit-${hit.objectRef}`,
          group: 'records',
          title: hit.title,
          subtitle,
          code: hit.title,
          icon: kindIcons[sourceKind] ?? FileText,
          // The server already matched (Greek folding, prefixes); keep the hit visible whatever field matched.
          keywords: [text],
          ...(recordKind ? { kind: recordKind } : {}),
          onAction: () => {
            if (route) go(route);
          },
        };
      }
    },
    [go, t],
  );

  const onOpenInNewTab = useCallback((item: PaletteItem) => {
    // Items open by route; a new tab needs the URL, so only hits and recents carry one through `id`.
    const objectRef = item.id.replace(/^(hit|recent)-/, '');
    const route = item.id === objectRef ? null : routeForObject(objectRef);
    if (route) window.open(route, '_blank', 'noopener');
  }, []);

  return (
    <CommandPalette
      isOpen={isOpen}
      onOpenChange={onOpenChange}
      items={items}
      onSearch={onSearch}
      onOpenInNewTab={onOpenInNewTab}
    />
  );
}
