import { Boxes, ShoppingCart, Wallet, Wrench } from 'lucide-react';
import { Link, Outlet } from 'react-router-dom';
import { generalSettings } from '@/config/general.config';
import { useT } from '@/i18n/i18n';
import { toAbsoluteUrl } from '@/lib/helpers';
import { cn } from '@/lib/utils';
import { Card, CardContent } from '@/components/ui/card';

const FEATURES = [
  { icon: ShoppingCart, key: 'auth.brand.sales' },
  { icon: Wrench, key: 'auth.brand.serviceOrders' },
  { icon: Boxes, key: 'auth.brand.stock' },
  { icon: Wallet, key: 'auth.brand.finance' },
] as const;

/**
 * The layout of the auth pages (template: auth/layouts/branded.tsx): the form, and a panel of
 * the brand in place of the screenshots of the template.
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

      <div className="relative order-1 overflow-hidden bg-gradient-to-br from-blue-600 to-blue-800 text-white lg:order-2 lg:m-5 lg:rounded-xl">
        <div aria-hidden className="absolute -end-24 -top-24 size-96 rounded-full bg-white/10" />
        <div aria-hidden className="absolute -bottom-32 -start-20 size-80 rounded-full bg-white/5" />
        <div className="relative flex h-full flex-col gap-8 p-8 lg:justify-center lg:p-16">
          <Link to="/" aria-label={generalSettings.appName} className="flex items-center gap-3">
            <img src={toAbsoluteUrl('/media/app/decisao-mark.svg')} className="size-10 rounded-lg bg-white p-1" alt="" />
            <span className="text-xl font-semibold">{generalSettings.appName}</span>
          </Link>
          <div className="flex max-w-md flex-col gap-3">
            <h2 className="text-3xl font-semibold">{t('auth.brand.title')}</h2>
            <p className="text-base text-white/80">{t('auth.brand.subtitle')}</p>
          </div>
          <ul className="hidden max-w-md grid-cols-2 gap-3 lg:grid">
            {FEATURES.map(({ icon: Icon, key }) => (
              <li key={key} className="flex items-center gap-2.5 rounded-lg bg-white/10 px-3.5 py-3 text-sm font-medium">
                <Icon className="size-4.5 shrink-0" /> {t(key)}
              </li>
            ))}
          </ul>
        </div>
      </div>
    </div>
  );
}
