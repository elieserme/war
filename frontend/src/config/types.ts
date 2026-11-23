import { type IconComponent } from '@/components/icons';

export interface MenuItem {
  title?: string;
  desc?: string;
  img?: string;
  icon?: IconComponent;
  path?: string;
  rootPath?: string;
  childrenIndex?: number;
  heading?: string;
  children?: MenuConfig;
  disabled?: boolean;
  collapse?: boolean;
  collapseTitle?: string;
  expandTitle?: string;
  badge?: string;
  separator?: boolean;
  /** The permission to see the item; a list: any of them (06 §6). */
  permission?: string | string[];
  /** Only admins and owners (the link to the admin panel). */
  adminOnly?: boolean;
  /** A link out of the app (opens in a new tab). */
  external?: boolean;
}

export type MenuConfig = MenuItem[];
