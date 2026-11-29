import type { ModuleNav } from '../../app-shell/moduleRegistry';

export default {
  order: 40,
  items: [
    { id: 'policies', to: '/policies' },
    { id: 'policies', to: '/policies/quotes', label: 'quotes' },
  ],
} satisfies ModuleNav;
