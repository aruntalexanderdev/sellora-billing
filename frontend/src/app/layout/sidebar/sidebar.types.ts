export interface SidebarNavItem {
  label: string;
  routerLink: string;
  active?: boolean;
  badge?: string;
}

export interface SidebarNavSubgroup {
  key: string;
  label: string;
  items: SidebarNavItem[];
}

export interface SidebarNavGroup {
  key: string;
  label: string;
  /** Divider heading; rendered above the first visible group of a section. */
  section?: string;
  /** One-entry group rendered as a plain link without a collapsible header. */
  standalone: boolean;
  items: SidebarNavItem[];
  subgroups: SidebarNavSubgroup[];
}
