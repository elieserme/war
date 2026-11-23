import { ImgHTMLAttributes, useState } from 'react';
import { ImageOff } from '@/components/icons';
import { cn } from '@/lib/utils';

/** An image that shows a placeholder when it does not load (the storage down, or the memory storage of the tests). */
export function SafeImage({ src, className, alt = '', ...props }: ImgHTMLAttributes<HTMLImageElement>) {
  const [failed, setFailed] = useState(false);
  if (!src || failed) {
    return (
      <span className={cn('flex items-center justify-center bg-muted text-muted-foreground', className)} role="img" aria-label={alt || 'Imagem indisponível'}>
        <ImageOff className="size-1/4 max-h-8 max-w-8 min-h-4 min-w-4" />
      </span>
    );
  }
  return <img src={src} alt={alt} className={className} loading="lazy" decoding="async" onError={() => setFailed(true)} {...props} />;
}
