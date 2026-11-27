import { useTheme } from 'next-themes';
import { useT } from '@/i18n/i18n';
import { Moon, Sun } from '@/components/icons';

/**
 * The theme switcher of the website (layouts/partials/footer.html): a tab fixed at the bottom
 * right of every page, the auth pages included. Dark tab with the moon on the light theme, light
 * tab with the sun on the dark one; a click flips the theme and keeps it (until then it follows
 * the system). The concave corners and the icon's slide are .theme-toggle of globals.css.
 */
export function ThemeToggle() {
  const t = useT();
  const { resolvedTheme, setTheme } = useTheme();
  const isDark = resolvedTheme === 'dark';
  const label = t(isDark ? 'layout.theme.toLight' : 'layout.theme.toDark');

  return (
    <button
      type="button"
      onClick={() => setTheme(isDark ? 'light' : 'dark')}
      aria-label={label}
      title={label}
      className="theme-toggle fixed right-0 bottom-5 z-40 flex size-12 cursor-pointer items-center justify-center rounded-l-2xl bg-foreground text-background outline-none focus-visible:ring-[3px] focus-visible:ring-ring/50 print:hidden"
    >
      {/* key: a new span per theme, so the icon slides in again on each switch */}
      <span key={isDark ? 'dark' : 'light'} className="theme-toggle-icon flex">
        {isDark ? <Sun className="size-6" weight="regular" /> : <Moon className="size-6" weight="regular" />}
      </span>
    </button>
  );
}
