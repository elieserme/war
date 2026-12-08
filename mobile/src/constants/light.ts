import {
  ITheme,
  ThemeColors,
  ThemeGradients,
  ThemeSizes,
  ThemeSpacing,
} from './types';

import {THEME as commonTheme} from './theme';

export const COLORS: ThemeColors = {
  // Website light palette (--color-secondary, --color-primary-*, --color-background-*, --color-stroke-*)
  text: '#1A1A1C',

  // base brand colors
  /** Website --color-primary-500 */
  primary: '#864FFE',
  /** Refined cool slate */
  secondary: '#475569',
  /** Warm amber accent */
  tertiary: '#D97706',

  // non-colors
  black: '#1A1A1C',
  white: '#FFFFFF',

  dark: '#181D26',
  light: '#F0F2F6',

  // muted neutral text (AA contrast on white & #F4F5F8)
  gray: '#64748B',

  // refined semantic colors harmonized with website --color-ns-* accents
  danger: '#E11D48',
  warning: '#D97706',
  success: '#16A34A',
  info: '#0891B2',

  /** UI surfaces & hairlines (website --color-background-1/3/4 & --color-stroke-1) */
  card: '#FFFFFF',
  background: '#F4F5F8',
  surface: '#F0F2F6',
  border: '#DFE4EB',
  muted: '#64748B',
  primarySoft: '#F4F2FE',

  /** UI color for shadowColor */
  shadow: '#0F172A',
  overlay: 'rgba(15, 18, 23, 0.45)',

  /** UI color for input borderColor on focus */
  focus: '#864FFE',
  input: '#1A1A1C',

  /** UI color for switch checked/active color */
  switchOn: '#864FFE',
  switchOff: '#D7DDE5',

  /** UI color for checkbox icon checked/active color */
  checkbox: ['#A585FF', '#7C31F6'],
  checkboxIcon: '#FFFFFF',

  /** social colors */
  facebook: '#3B5998',
  twitter: '#55ACEE',
  dribbble: '#EA4C89',

  /** icon tint color */
  icon: '#475569',

  /** blur tint color */
  blurTint: 'light',

  /** link color */
  link: '#7C31F6',
};

export const GRADIENTS: ThemeGradients = {
  // Website --color-primary-400 -> --color-primary-600
  primary: ['#A585FF', '#7C31F6'],
  secondary: ['#334155', '#1A1A1C'],
  info: ['#38BDF8', '#0284C7'],
  success: ['#34D399', '#059669'],
  warning: ['#FBBF24', '#EA580C'],
  danger: ['#FB7185', '#E11D48'],

  light: ['#FCFCFD', '#F0F2F6'],
  dark: ['#181D26', '#070B10'],

  white: ['#FFFFFF', '#F4F5F8'],
  black: ['#1F252F', '#0F1217'],

  divider: ['rgba(223, 228, 235, 0.1)', 'rgba(223, 228, 235, 0.9)'],
  menu: [
    'rgba(223, 228, 235, 0.1)',
    'rgba(148, 163, 184, 0.45)',
    'rgba(223, 228, 235, 0.1)',
  ],
};

export const SIZES: ThemeSizes = {
  // global sizes
  base: 8,
  text: 14,
  radius: 6,
  padding: 20,

  // font sizes (balanced mobile scale)
  h1: 36,
  h2: 30,
  h3: 26,
  h4: 22,
  h5: 18,
  p: 15,

  // button sizes
  buttonBorder: 1,
  buttonRadius: 12,
  socialSize: 64,
  socialRadius: 16,
  socialIconSize: 26,

  // refined soft shadow
  shadowOffsetWidth: 0,
  shadowOffsetHeight: 4,
  shadowOpacity: 0.06,
  shadowRadius: 10,
  elevation: 2,

  // input sizes
  inputHeight: 48,
  inputBorder: 1,
  inputRadius: 12,
  inputPadding: 14,

  // card sizes
  cardRadius: 18,
  cardPadding: 14,

  // image sizes
  imageRadius: 14,
  avatarSize: 32,
  avatarRadius: 16,

  // switch sizes
  switchWidth: 50,
  switchHeight: 26,
  switchThumb: 22,

  // checkbox sizes
  checkboxWidth: 20,
  checkboxHeight: 20,
  checkboxRadius: 6,
  checkboxIconWidth: 10,
  checkboxIconHeight: 8,

  // product link size
  linkSize: 12,

  /** font size multiplier: for maxFontSizeMultiplier prop */
  multiplier: 2,
};

export const SPACING: ThemeSpacing = {
  /** xs: 4px */
  xs: SIZES.base * 0.5,
  /** s: 8px */
  s: SIZES.base * 1,
  /** sm: 16px */
  sm: SIZES.base * 2,
  /** m: 24px */
  m: SIZES.base * 3,
  /** md: 32px */
  md: SIZES.base * 4,
  /** l: 40px */
  l: SIZES.base * 5,
  /** xl: 48px */
  xl: SIZES.base * 6,
  /** xxl: 56px */
  xxl: SIZES.base * 7,
};

export const THEME: ITheme = {
  ...commonTheme,
  colors: COLORS,
  gradients: GRADIENTS,
  sizes: {...SIZES, ...commonTheme.sizes, ...SPACING},
};
