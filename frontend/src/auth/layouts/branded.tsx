import { Boxes, ShoppingCart, Wallet, Wrench } from '@/components/icons';
import { Link, Outlet } from 'react-router-dom';
import { generalSettings } from '@/config/general.config';
import { useT } from '@/i18n/i18n';
import { cn } from '@/lib/utils';
import { Card, CardContent } from '@/components/ui/card';
import { BrandLogo } from '@/components/erp/brand';
import lightImage from '@/assets/ns-img-25.webp';
import darkImage from '@/assets/ns-img-221.webp';

const FEATURES = [
  { icon: ShoppingCart, key: 'auth.brand.sales' },
  { icon: Wrench, key: 'auth.brand.serviceOrders' },
  { icon: Boxes, key: 'auth.brand.stock' },
  { icon: Wallet, key: 'auth.brand.finance' },
] as const;

/**
 * The layout of the auth pages: the form, and a panel of the brand.
 */
export function BrandedLayout({ wide = false }: { wide?: boolean }) {
  const t = useT();
  return (
    <div className="grid grow lg:grid-cols-2">
      <div className="order-2 flex items-center justify-center p-6 lg:order-1 lg:p-10">
        <Card className={cn('w-full', wide ? 'max-w-[560px]' : 'max-w-[400px]')}>
          <CardContent className="p-6">
            <Outlet />
          </CardContent>
        </Card>
      </div>

      <div className="relative order-1 overflow-hidden bg-[#f3f0fb] text-foreground lg:order-2 lg:m-5 lg:rounded-xl dark:bg-[#1a1530] dark:text-white">
        {/* Images of the website: ns-img-25 (light theme), ns-img-221 (dark: a transparent glow on the
            violet of the panel, darkened so the white text reads) */}
        <img src={lightImage} alt="" aria-hidden decoding="async" className="absolute inset-0 size-full object-cover dark:hidden" />
        <img
          src={darkImage}
          alt=""
          aria-hidden
          decoding="async"
          className="absolute inset-0 hidden size-full object-cover dark:block"
        />
        <div
          aria-hidden
          className="absolute inset-0 bg-white/20 dark:bg-transparent dark:bg-gradient-to-br dark:from-black/40 dark:via-black/20 dark:to-transparent"
        />
        <div className="relative flex h-full flex-col gap-8 p-8 lg:justify-center lg:p-16">
          <Link to="/" aria-label={generalSettings.appName} className="self-start">
            {/* The logo of the theme: dark ink on the light image, white on the dark one */}
            <BrandLogo tone="auto" className="h-16 w-auto lg:h-20" alt={generalSettings.appName} />
          </Link>
          <div className="flex max-w-md flex-col gap-3">
            <h2 className="text-3xl font-semibold">{t('auth.brand.title')}</h2>
            <p className="text-base text-foreground/75 dark:text-white/80">{t('auth.brand.subtitle')}</p>
          </div>
          <ul className="hidden max-w-md grid-cols-2 gap-3 lg:grid">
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
