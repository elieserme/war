import { Spinner } from '@/components/ui/spinner';
import { BrandLogo } from '@/components/erp/brand';

/** The whole screen while the session loads. */
export function ScreenLoader() {
  return (
    <div className="fixed inset-0 z-50 flex flex-col items-center justify-center gap-3">
      <BrandLogo className="h-12 w-auto max-w-none" />
      <Spinner className="text-muted-foreground" />
    </div>
  );
}
