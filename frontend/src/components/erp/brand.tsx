import { toAbsoluteUrl } from '@/lib/helpers';
import { cn } from '@/lib/utils';

/**
 * The marks of decisao.net (the SVGs of the website, website/assets/cache/images/shared): the symbol of the three rings and the whole logo.
 * tone "auto" follows the theme (dark ink on light, white on dark); "white" is for a
 * background of the brand color.
 */
type Tone = 'auto' | 'white';

export function BrandMark({ className, tone = 'auto' }: { className?: string; tone?: Tone }) {
  const dark = toAbsoluteUrl('/media/brand/mark-dark.svg');
  if (tone === 'white') return <img src={dark} className={className} alt="" />;
  return (
    <>
      <img src={toAbsoluteUrl('/media/brand/mark.svg')} className={cn('dark:hidden', className)} alt="" />
      <img src={dark} className={cn('hidden dark:block', className)} alt="" />
    </>
  );
}

export function BrandLogo({ className, tone = 'auto', alt = 'decisao.net' }: { className?: string; tone?: Tone; alt?: string }) {
  const dark = { src: toAbsoluteUrl('/media/brand/logo-dark.svg') };
  if (tone === 'white') return <img {...dark} className={className} alt={alt} />;
  return (
    <>
      <img src={toAbsoluteUrl('/media/brand/logo.svg')} className={cn('dark:hidden', className)} alt={alt} />
      <img {...dark} className={cn('hidden dark:block', className)} alt={alt} />
    </>
  );
}
