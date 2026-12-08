import {
  ITheme,
  ThemeColors,
  ThemeGradients,
  ThemeSizes,
  ThemeSpacing,
} from './types';

import {THEME as commonTheme} from './theme';

export const COLORS: ThemeColors = {
  // Website dark palette (--color-accent, --color-primary-400, --color-background-6/7/9, --color-stroke-7)
  text: '#FCFCFC',

  // base brand colors
  /** Website --color-primary-400 (luminous on dark obsidian) */
  primary: '#A585FF',
  /** Balanced slate for dark surfaces */
  secondary: '#94A3B8',
  /** Warm amber accent */
  tertiary: '#FBBF24',

  // non-colors
  black: '#0F1217',
  white: '#FFFFFF',

  dark: '#070B10',
  light: '#1F252F',

  // muted neutral text on obsidian dark
  gray: '#94A3B8',

  // luminous semantic colors readable on #181D26 cards
  danger: '#FB7185',
  warning: '#FBBF24',
  success: '#4ADE80',
  info: '#38BDF8',

  /** UI surfaces & hairlines (website --color-background-6/7/9 & --color-stroke-7) */
  card: '#181D26',
  background: '#0F1217',
  surface: '#1F252F',
  border: '#2A333E',
  muted: '#94A3B8',
  primarySoft: 'rgba(134, 79, 254, 0.20)',

  /** UI color for shadowColor */
  shadow: '#000000',
  overlay: 'rgba(7, 11, 16, 0.65)',

  /** UI color for input borderColor on focus */
  focus: '#A585FF',
  input: '#FCFCFC',

  /** UI color for switch checked/active color */
  switchOn: '#864FFE',
  switchOff: '#2A333E',

  /** UI color for checkbox icon checked/active color */
  checkbox: ['#A585FF', '#7C31F6'],
  checkboxIcon: '#FFFFFF',

  /** social colors */
  facebook: '#3B5998',
  twitter: '#55ACEE',
  dribbble: '#EA4C89',

  /** icon tint color */
  icon: '#E2E8F0',

  /** blur tint color */
  blurTint: 'dark',

  /** link color */
  link: '#A585FF',
};

export const GRADIENTS: ThemeGradients = {
  // Website --color-primary-400 -> --color-primary-600
  primary: ['#A585FF', '#7C31F6'],
  secondary: ['#334155', '#1E293B'],
  info: ['#38BDF8', '#0284C7'],
  success: ['#34D399', '#059669'],
  warning: ['#FBBF24', '#EA580C'],
  danger: ['#FB7185', '#E11D48'],

  light: ['#2A333E', '#1F252F'],
  dark: ['#181D26', '#070B10'],

  white: ['#2A333E', '#1F252F'],
  black: ['#181D26', '#070B10'],

  divider: ['rgba(42, 51, 62, 0)', 'rgba(48, 59, 73, 0.85)'],
  menu: [
    'rgba(255, 255, 255, 0.0)',
    'rgba(165, 133, 255, 0.30)',
    'rgba(255, 255, 255, 0.0)',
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

  // refined dark shadow
  shadowOffsetWidth: 0,
  shadowOffsetHeight: 4,
  shadowOpacity: 0.28,
  shadowRadius: 12,
  elevation: 3,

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
