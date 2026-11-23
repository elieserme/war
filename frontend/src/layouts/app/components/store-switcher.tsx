import { Check, ChevronsUpDown, Store as StoreIcon } from '@/components/icons';
import { useT } from '@/i18n/i18n';
import { useStore } from '@/providers/store-provider';
import { Button } from '@/components/ui/button';
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from '@/components/ui/dropdown-menu';

/** The store of the screens (06 §6): every store the user sees, or one of them. */
export function StoreSwitcher() {
  const t = useT();
  const { stores, store, setStoreId, loading } = useStore();
  if (loading || stores.length === 0) return null;
  // A single store: nothing to choose, just shown
  if (stores.length === 1) {
    return (
      <span className="inline-flex items-center gap-1.5 text-sm text-muted-foreground">
        <StoreIcon className="size-4" /> {stores[0].name}
      </span>
    );
  }
  return (
    <DropdownMenu>
      <DropdownMenuTrigger asChild>
        <Button variant="outline" size="sm" aria-label={t('layout.store.choose')}>
          <StoreIcon />
          <span className="max-w-[180px] truncate">{store?.name ?? t('layout.store.all')}</span>
          <ChevronsUpDown className="text-muted-foreground" />
        </Button>
      </DropdownMenuTrigger>
      <DropdownMenuContent align="end" className="w-60">
        <DropdownMenuLabel>{t('layout.store.choose')}</DropdownMenuLabel>
        <DropdownMenuItem onSelect={() => setStoreId(null)}>
          <Check className={store ? 'invisible' : ''} /> {t('layout.store.all')}
        </DropdownMenuItem>
        <DropdownMenuSeparator />
        {stores.map((item) => (
          <DropdownMenuItem key={item.id} onSelect={() => setStoreId(item.id)}>
            <Check className={store?.id === item.id ? '' : 'invisible'} /> <span className="truncate">{item.name}</span>
          </DropdownMenuItem>
        ))}
      </DropdownMenuContent>
    </DropdownMenu>
  );
}
