import { Skeleton } from '@/components/ui/skeleton';

/** What shows while the chunk of a page loads: the shape of a page (title, toolbar, content). */
export function PageFallback() {
  return (
    <div className="space-y-5" aria-busy="true" aria-label="Carregando">
      <Skeleton className="h-9 w-1/3" />
      <Skeleton className="h-10 w-full" />
      <Skeleton className="h-96 w-full" />
    </div>
  );
}
