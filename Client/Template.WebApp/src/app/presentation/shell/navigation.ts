import {
  lucideBuilding2,
  lucideCalendarRange,
  lucideChartColumn,
  lucideCircleCheck,
  lucideFileText,
  lucideLayoutDashboard,
  lucidePackage,
  lucidePackageCheck,
  lucidePiggyBank,
  lucideRuler,
  lucideScale,
  lucideShieldCheck,
  lucideShoppingCart,
  lucideTags,
  lucideTruck,
  lucideUserCog,
  lucideUsers,
  lucideWallet,
} from '@ng-icons/lucide';

export interface NavItem {
  readonly labelKey: string;
  readonly link: string;
  readonly icon: string;
  /** Visible when the user holds any of these permissions; empty means always visible. */
  readonly anyOf: readonly string[];
}

/** One entry of the menu rail. A section with several visible pages also shows them as tabs above its list pages. */
export interface NavGroup {
  readonly labelKey: string;
  readonly icon: string;
  /** Route prefixes that belong to the section, so detail pages keep their menu entry highlighted. */
  readonly routes: readonly string[];
  readonly items: readonly NavItem[];
}

export const NAV_ICONS = {
  lucideBuilding2,
  lucideCalendarRange,
  lucideChartColumn,
  lucideCircleCheck,
  lucideFileText,
  lucideLayoutDashboard,
  lucidePackage,
  lucidePackageCheck,
  lucidePiggyBank,
  lucideRuler,
  lucideScale,
  lucideShieldCheck,
  lucideShoppingCart,
  lucideTags,
  lucideTruck,
  lucideUserCog,
  lucideUsers,
  lucideWallet,
};

/** Sections offered first in the bottom bar of a phone, from the most to the least used away from a desk. */
export const QUICK_NAVIGATION: readonly string[] = [
  '/requisitions',
  '/approvals',
  '/receiving',
  '/sourcing',
  '/purchasing',
  '/budget',
  '/admin',
  '/suppliers',
  '/organization',
  '/reports',
  '/audit',
];

export const NAVIGATION: readonly NavGroup[] = [
  {
    labelKey: 'nav.dashboard',
    icon: 'lucideLayoutDashboard',
    routes: ['/'],
    items: [
      {
        labelKey: 'nav.dashboard',
        link: '/',
        icon: 'lucideLayoutDashboard',
        anyOf: [],
      },
    ],
  },
  {
    labelKey: 'navGroups.requisitions',
    icon: 'lucideFileText',
    routes: ['/requisitions'],
    items: [
      {
        labelKey: 'nav.myRequisitions',
        link: '/requisitions/mine',
        icon: 'lucideFileText',
        anyOf: ['requisitions.create'],
      },
      {
        labelKey: 'nav.teamRequisitions',
        link: '/requisitions/team',
        icon: 'lucideUsers',
        anyOf: ['requisitions.read-team', 'requisitions.read-all'],
      },
    ],
  },
  {
    labelKey: 'nav.sourcing',
    icon: 'lucideScale',
    routes: ['/sourcing'],
    items: [
      {
        labelKey: 'nav.sourcing',
        link: '/sourcing',
        icon: 'lucideScale',
        anyOf: ['sourcing.rfqs.manage', 'sourcing.quotes.read'],
      },
    ],
  },
  {
    labelKey: 'nav.approvals',
    icon: 'lucideCircleCheck',
    routes: ['/approvals'],
    items: [
      {
        labelKey: 'nav.approvals',
        link: '/approvals/inbox',
        icon: 'lucideCircleCheck',
        anyOf: ['approvals.decide'],
      },
    ],
  },
  {
    labelKey: 'navGroups.purchaseOrders',
    icon: 'lucideShoppingCart',
    routes: ['/purchasing'],
    items: [
      {
        labelKey: 'nav.purchaseOrders',
        link: '/purchasing/orders',
        icon: 'lucideShoppingCart',
        anyOf: ['purchasing.orders.read'],
      },
    ],
  },
  {
    labelKey: 'nav.receiving',
    icon: 'lucidePackageCheck',
    routes: ['/receiving'],
    items: [
      {
        labelKey: 'nav.receiving',
        link: '/receiving/queue',
        icon: 'lucidePackageCheck',
        anyOf: ['receiving.receipts.create'],
      },
    ],
  },
  {
    labelKey: 'navGroups.budget',
    icon: 'lucidePiggyBank',
    routes: ['/budget'],
    items: [
      {
        labelKey: 'nav.budgetPeriods',
        link: '/budget/periods',
        icon: 'lucideCalendarRange',
        anyOf: ['budget.read'],
      },
      {
        labelKey: 'nav.budgetAllocations',
        link: '/budget/allocations',
        icon: 'lucidePiggyBank',
        anyOf: ['budget.read'],
      },
    ],
  },
  {
    labelKey: 'nav.suppliers',
    icon: 'lucideTruck',
    routes: ['/suppliers'],
    items: [
      {
        labelKey: 'nav.suppliers',
        link: '/suppliers',
        icon: 'lucideTruck',
        anyOf: ['suppliers.read'],
      },
    ],
  },
  {
    labelKey: 'navGroups.masterData',
    icon: 'lucideTags',
    routes: ['/organization', '/catalog'],
    items: [
      {
        labelKey: 'nav.departments',
        link: '/organization/departments',
        icon: 'lucideBuilding2',
        anyOf: ['organization.read'],
      },
      {
        labelKey: 'nav.costCenters',
        link: '/organization/cost-centers',
        icon: 'lucideWallet',
        anyOf: ['organization.read'],
      },
      {
        labelKey: 'nav.categories',
        link: '/catalog/categories',
        icon: 'lucideTags',
        anyOf: ['catalog.read'],
      },
      {
        labelKey: 'nav.units',
        link: '/catalog/units',
        icon: 'lucideRuler',
        anyOf: ['catalog.read'],
      },
      {
        labelKey: 'nav.items',
        link: '/catalog/items',
        icon: 'lucidePackage',
        anyOf: ['catalog.read'],
      },
    ],
  },
  {
    labelKey: 'nav.reports',
    icon: 'lucideChartColumn',
    routes: ['/reports'],
    items: [
      {
        labelKey: 'nav.reports',
        link: '/reports',
        icon: 'lucideChartColumn',
        anyOf: ['reports.request'],
      },
    ],
  },
  {
    labelKey: 'nav.users',
    icon: 'lucideUserCog',
    routes: ['/admin'],
    items: [
      {
        labelKey: 'nav.users',
        link: '/admin/users',
        icon: 'lucideUserCog',
        anyOf: ['access.users.manage'],
      },
    ],
  },
  {
    labelKey: 'nav.audit',
    icon: 'lucideShieldCheck',
    routes: ['/audit'],
    items: [
      {
        labelKey: 'nav.audit',
        link: '/audit',
        icon: 'lucideShieldCheck',
        anyOf: ['audit.read'],
      },
    ],
  },
];
