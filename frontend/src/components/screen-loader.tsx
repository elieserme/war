import { Spinner } from '@/components/ui/spinner';
import { toAbsoluteUrl } from '@/lib/helpers';

/** The whole screen while the session loads. */
export function ScreenLoader() {
  return (
    <div className="fixed inset-0 z-50 flex flex-col items-center justify-center gap-3">
      <img className="h-10 max-w-none" src={toAbsoluteUrl('/media/app/decisao-mark.svg')} alt="" />
      <Spinner className="text-muted-foreground" />
    </div>
  );
}
