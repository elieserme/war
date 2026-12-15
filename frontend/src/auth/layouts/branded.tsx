import { Boxes, ShoppingCart, Wallet, Wrench } from '@/components/icons';
import { Link, Outlet } from 'react-router-dom';
import { generalSettings } from '@/config/general.config';
import { useT } from '@/i18n/i18n';
import { cn } from '@/lib/utils';
import { Card, CardContent } from '@/components/ui/card';
import { BrandLogo } from '@/components/erp/brand';
import panelImage from '@/assets/ns-img-221.webp';

const FEATURES = [
  { icon: ShoppingCart, key: 'auth.brand.sales' },
  { icon: Wrench, key: 'auth.brand.serviceOrders' },
  { icon: Boxes, key: 'auth.brand.stock' },
  { icon: Wallet, key: 'auth.brand.finance' },
] as const;

/**
 * The layout of the auth pages: the form, and a panel of the brand beside it on a wide screen
 * (hidden on a phone, where it pushed the form below the fold).
 */
export function BrandedLayout({ wide = false }: { wide?: boolean }) {
  const t = useT();
  return (
    <div className="grid grow lg:grid-cols-2">
      <div className="flex flex-col items-center justify-center gap-6 p-6 lg:p-10">
        {/* On a phone the panel is hidden: the logo stays, above the form */}
        <Link to="/" aria-label={generalSettings.appName} className="lg:hidden">
          <BrandLogo tone="auto" className="h-12 w-auto" alt={generalSettings.appName} />
        </Link>
        <Card className={cn('w-full', wide ? 'max-w-[560px]' : 'max-w-[400px]')}>
          <CardContent className="p-6">
            <Outlet />
          </CardContent>
        </Card>
      </div>

      <div className="relative m-5 hidden overflow-hidden rounded-xl bg-[#f3f0fb] text-foreground lg:block dark:bg-[#1a1530] dark:text-white">
        {/* ns-img-221 of the website in both themes: a transparent glow, on the light or the dark
            violet of the panel; darkened in the dark theme so the white text reads */}
        <img src={panelImage} alt="" aria-hidden decoding="async" className="absolute inset-0 size-full object-cover" />
        <div
          aria-hidden
          className="absolute inset-0 bg-white/20 dark:bg-transparent dark:bg-gradient-to-br dark:from-black/40 dark:via-black/20 dark:to-transparent"
        />
        <div className="relative flex h-full flex-col justify-center gap-8 p-16">
          <Link to="/" aria-label={generalSettings.appName} className="self-start">
            {/* The logo of the theme: dark ink on the light panel, white on the dark one */}
            <BrandLogo tone="auto" className="h-20 w-auto" alt={generalSettings.appName} />
          </Link>
          <div className="flex max-w-md flex-col gap-3">
            <h2 className="text-3xl font-semibold">{t('auth.brand.title')}</h2>
            <p className="text-base text-foreground/75 dark:text-white/80">{t('auth.brand.subtitle')}</p>
          </div>
          <ul className="grid max-w-md grid-cols-2 gap-3">
            {FEATURES.map(({ icon: Icon, key }) => (
              <li
                key={key}
                className="flex items-center gap-2.5 rounded-lg bg-white/60 px-3.5 py-3 text-sm font-medium backdrop-blur-sm dark:bg-white/10"
              >
                <Icon className="size-4.5 shrink-0" /> {t(key)}
              </li>
            ))}
          </ul>
        </div>
      </div>
    </div>
  );
}
