/**
 * The searches of the sale screens: a product (by name, SKU or barcode; Enter on a code read
 * by the scanner goes to GET /products/lookup) and a customer (by name or CPF/CNPJ).
 */
import { forwardRef, KeyboardEvent, useEffect, useImperativeHandle, useRef, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Check, ChevronsUpDown, Search, UserRound, X } from '@/components/icons';
import { toast } from 'sonner';
import { api, ApiError, errorMessage } from '@/api/client';
import { useAuth } from '@/auth/auth-context';
import { cn } from '@/lib/utils';
import { formatMoney } from '@/shared/format';
import { Button } from '@/components/ui/button';
import { Command, CommandEmpty, CommandGroup, CommandInput, CommandItem, CommandList } from '@/components/ui/command';
import { InputGroup, InputGroupAddon, InputGroupButton, InputGroupInput } from '@/components/ui/input-group';
import { Popover, PopoverContent, PopoverTrigger } from '@/components/ui/popover';
import { currentPrice, type Product } from '@/pages/registry/products/product-model';
import { formatDocument, type PartnerRow } from '@/pages/registry/partners/partners-page';
import { SafeImage } from './safe-image';

/** The value typed, 250 ms after the user stops. */
export function useDebounced<T>(value: T, delay = 250): T {
  const [debounced, setDebounced] = useState(value);
  useEffect(() => {
    const timer = setTimeout(() => setDebounced(value), delay);
    return () => clearTimeout(timer);
  }, [value, delay]);
  return debounced;
}

/** A code read by a scanner or typed: digits of an EAN, or a SKU without spaces. */
const looksLikeCode = (text: string) => /^\S{3,}$/.test(text) && (/^\d{8,14}$/.test(text) || /\d/.test(text));

export interface ProductSearchHandle {
  focus: () => void;
}

/** The search of a product to add: the results below the box, Enter takes the first one. */
export const ProductSearch = forwardRef<
  ProductSearchHandle,
  { onPick: (product: Product) => void; placeholder?: string; className?: string; autoFocus?: boolean }
>(function ProductSearch({ onPick, placeholder = 'Buscar produto por nome, SKU ou código de barras', className, autoFocus }, ref) {
  const { company } = useAuth();
  const input = useRef<HTMLInputElement>(null);
  const [text, setText] = useState('');
  const [open, setOpen] = useState(false);
  const [active, setActive] = useState(0);
  const q = useDebounced(text.trim());
  useImperativeHandle(ref, () => ({ focus: () => input.current?.focus() }));

  const query = useQuery({
    queryKey: ['products', company?.id, 'search', q],
    queryFn: ({ signal }) => api.get<Product[]>('/products', { q, size: 8, active: 'true', sort: 'name' }, { signal }),
    enabled: q.length >= 2,
  });
  // The results of what is typed only: while the debounce runs, the old ones are not shown
  const settled = text.trim() === q;
  const results = q.length >= 2 && settled ? (query.data ?? []) : [];
  const searching = !settled || query.isFetching;

  const pick = (product: Product) => {
    onPick(product);
    setText('');
    setOpen(false);
    setActive(0);
    input.current?.focus();
  };

  async function onKeyDown(event: KeyboardEvent<HTMLInputElement>) {
    if (event.key === 'ArrowDown') {
      event.preventDefault();
      setActive((index) => Math.min(index + 1, results.length - 1));
    } else if (event.key === 'ArrowUp') {
      event.preventDefault();
      setActive((index) => Math.max(index - 1, 0));
    } else if (event.key === 'Escape') {
      setOpen(false);
    } else if (event.key === 'Enter') {
      event.preventDefault();
      const typed = text.trim();
      if (!typed) return;
      // A code (the scanner types it and presses Enter): the exact product
      if (looksLikeCode(typed)) {
        try {
          pick(await api.get<Product>('/products/lookup', { code: typed }));
          return;
        } catch (error) {
          if (!(error instanceof ApiError && error.status === 404)) {
            toast.error(errorMessage(error));
            return;
          }
        }
      }
      const result = results[active];
      if (result) pick(result);
      else if (looksLikeCode(typed)) toast.error(`Nenhum produto com o código ${typed}.`);
    }
  }

  return (
    <div className={cn('relative', className)}>
      <InputGroup>
        <InputGroupAddon>
          <Search />
        </InputGroupAddon>
        <InputGroupInput
          ref={input}
          value={text}
          autoFocus={autoFocus}
          placeholder={placeholder}
          aria-label="Buscar produto"
          role="combobox"
          aria-expanded={open && results.length > 0}
          onChange={(event) => {
            setText(event.target.value);
            setOpen(true);
            setActive(0);
          }}
          onFocus={() => setOpen(true)}
          onBlur={() => setTimeout(() => setOpen(false), 150)}
          onKeyDown={onKeyDown}
        />
        {text && (
          <InputGroupAddon align="inline-end">
            <InputGroupButton size="icon-xs" onClick={() => setText('')} aria-label="Limpar">
              <X />
            </InputGroupButton>
          </InputGroupAddon>
        )}
      </InputGroup>
      {open && text.trim().length >= 2 && (
        <ul role="listbox" className="absolute inset-x-0 top-full z-50 mt-1 max-h-80 overflow-auto rounded-md border border-border bg-popover p-1 shadow-md">
          {searching && results.length === 0 && <li className="px-3 py-2 text-sm text-muted-foreground">Buscando…</li>}
          {!searching && results.length === 0 && <li className="px-3 py-2 text-sm text-muted-foreground">Nenhum produto encontrado.</li>}
          {results.map((product, index) => {
            const { price } = currentPrice(product);
            return (
              <li
                key={product.id}
                role="option"
                aria-selected={index === active}
                className={cn('flex cursor-pointer items-center gap-3 rounded-sm px-2 py-1.5 text-sm', index === active && 'bg-accent')}
                onMouseEnter={() => setActive(index)}
                onMouseDown={(event) => {
                  event.preventDefault();
                  pick(product);
                }}
              >
                <SafeImage src={product.imageThumbUrl ?? undefined} className="size-8 shrink-0 rounded border border-border object-cover" />
                <div className="min-w-0 grow">
                  <div className="truncate font-medium text-foreground">{product.name}</div>
                  <div className="truncate text-xs text-muted-foreground">
                    {product.sku}
                    {product.kind === 'service' && ' · Serviço'}
                  </div>
                </div>
                <span className="shrink-0 font-medium text-foreground">{formatMoney(price)}</span>
              </li>
            );
          })}
        </ul>
      )}
    </div>
  );
});

export interface CustomerChoice {
  id: string;
  name: string;
  document: string | null;
  personType?: 'individual' | 'company';
}

/** The customer of a sale (or the supplier of a purchase): a combobox searching the partners; empty = the final consumer. */
export function CustomerPicker({
  role = 'customer',
  value,
  onChange,
  disabled,
  open: controlledOpen,
  onOpenChange,
  className,
}: {
  role?: 'customer' | 'supplier';
  value: CustomerChoice | null;
  onChange: (value: CustomerChoice | null) => void;
  disabled?: boolean;
  open?: boolean;
  onOpenChange?: (open: boolean) => void;
  className?: string;
}) {
  const { company } = useAuth();
  const [ownOpen, setOwnOpen] = useState(false);
  const open = controlledOpen ?? ownOpen;
  const setOpen = onOpenChange ?? setOwnOpen;
  const [text, setText] = useState('');
  const q = useDebounced(text.trim());
  const query = useQuery({
    queryKey: ['partners', company?.id, role, q],
    queryFn: ({ signal }) => api.get<PartnerRow[]>('/partners', { q: q.replace(/[.\-/]/g, '') || undefined, size: 10, [role === 'supplier' ? 'isSupplier' : 'isCustomer']: 'true', active: 'true', sort: 'name' }, { signal }),
    enabled: open,
  });

  return (
    <div className={cn('flex items-center gap-1', className)}>
      <Popover open={open} onOpenChange={setOpen}>
        <PopoverTrigger asChild>
          <Button type="button" variant="outline" role="combobox" aria-label={role === 'supplier' ? 'Fornecedor' : 'Cliente'} aria-expanded={open} className="w-full min-w-0 justify-between" disabled={disabled}>
            <span className="flex min-w-0 items-center gap-2">
              <UserRound className="size-4 shrink-0 text-muted-foreground" />
              <span className={cn('truncate', !value && 'text-muted-foreground')}>{value ? value.name : role === 'supplier' ? 'Escolha o fornecedor' : 'Consumidor final'}</span>
              {value?.document && <span className="hidden truncate text-xs text-muted-foreground sm:inline">{formatDocument({ document: value.document, personType: value.personType ?? (value.document.length === 11 ? 'individual' : 'company') })}</span>}
            </span>
            <ChevronsUpDown className="size-4 shrink-0 opacity-50" />
          </Button>
        </PopoverTrigger>
        <PopoverContent className="w-(--radix-popover-trigger-width) min-w-72 p-0" align="start">
          <Command shouldFilter={false}>
            <CommandInput placeholder="Nome, CPF ou CNPJ" value={text} onValueChange={setText} />
            <CommandList>
              <CommandEmpty>{query.isFetching ? 'Buscando…' : role === 'supplier' ? 'Nenhum fornecedor encontrado.' : 'Nenhum cliente encontrado.'}</CommandEmpty>
              <CommandGroup>
                {(query.data ?? []).map((partner) => (
                  <CommandItem
                    key={partner.id}
                    value={partner.id}
                    onSelect={() => {
                      onChange({ id: partner.id, name: partner.name, document: partner.document ?? null, personType: partner.personType });
                      setOpen(false);
                      setText('');
                    }}
                  >
                    <div className="min-w-0 grow">
                      <div className="truncate">{partner.name}</div>
                      <div className="truncate text-xs text-muted-foreground">{formatDocument(partner)}</div>
                    </div>
                    {value?.id === partner.id && <Check className="size-4" />}
                  </CommandItem>
                ))}
              </CommandGroup>
            </CommandList>
          </Command>
        </PopoverContent>
      </Popover>
      {value && !disabled && (
        <Button size="icon" type="button" variant="ghost" onClick={() => onChange(null)} aria-label={role === 'supplier' ? 'Remover o fornecedor' : 'Remover o cliente'}>
          <X />
        </Button>
      )}
    </div>
  );
}

/**
 * The brand of a product, searched on the API (?q=, 20 at a time): every brand can be chosen,
 * however many there are. The name of the chosen one is read by its id.
 */
export function BrandPicker({ id, value, onChange, disabled, empty = 'Sem marca' }: { id?: string; value: string | null; onChange: (value: string | null) => void; disabled?: boolean; empty?: string }) {
  const { company } = useAuth();
  const [open, setOpen] = useState(false);
  const [text, setText] = useState('');
  const q = useDebounced(text.trim());
  const query = useQuery({
    queryKey: ['brands', company?.id, 'search', q],
    queryFn: ({ signal }) => api.get<{ id: string; name: string }[]>('/brands', { q: q || undefined, size: 20, sort: 'name' }, { signal }),
    enabled: open,
  });
  const chosen = useQuery({
    queryKey: ['brands', company?.id, value],
    queryFn: ({ signal }) => api.get<{ id: string; name: string }>(`/brands/${value}`, undefined, { signal }),
    enabled: !!value,
    staleTime: 5 * 60_000,
  });
  const name = value ? (chosen.data?.name ?? (query.data ?? []).find((brand) => brand.id === value)?.name) : null;

  return (
    <div className="flex items-center gap-1">
      <Popover open={open} onOpenChange={setOpen}>
        <PopoverTrigger asChild>
          <Button id={id} type="button" variant="outline" role="combobox" aria-expanded={open} className="w-full min-w-0 justify-between font-normal" disabled={disabled}>
            <span className={cn('truncate', !value && 'text-muted-foreground')}>{value ? (name ?? 'Carregando…') : empty}</span>
            <ChevronsUpDown className="size-4 shrink-0 opacity-50" />
          </Button>
        </PopoverTrigger>
        <PopoverContent className="w-(--radix-popover-trigger-width) min-w-64 p-0" align="start">
          <Command shouldFilter={false}>
            <CommandInput placeholder="Buscar a marca" value={text} onValueChange={setText} />
            <CommandList>
              <CommandEmpty>{query.isFetching ? 'Buscando…' : 'Nenhuma marca encontrada.'}</CommandEmpty>
              <CommandGroup>
                {(query.data ?? []).map((brand) => (
                  <CommandItem
                    key={brand.id}
                    value={brand.id}
                    onSelect={() => {
                      onChange(brand.id);
                      setOpen(false);
                      setText('');
                    }}
                  >
                    <span className="grow truncate">{brand.name}</span>
                    {value === brand.id && <Check className="size-4" />}
                  </CommandItem>
                ))}
              </CommandGroup>
            </CommandList>
          </Command>
        </PopoverContent>
      </Popover>
      {value && !disabled && (
        <Button size="icon" type="button" variant="ghost" onClick={() => onChange(null)} aria-label="Remover a marca">
          <X />
        </Button>
      )}
    </div>
  );
}
