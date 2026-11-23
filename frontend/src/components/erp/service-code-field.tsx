/**
 * The código de tributação nacional of a service (docs/11 §11.2): searched in the national list of
 * the NFS-e (GET /utils/service-codes?q=, by the code or the words of the description). The value
 * of the form is the 6 digits ('' = none).
 */
import { ReactNode, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import type { Control, FieldPath, FieldValues } from 'react-hook-form';
import { Check, ChevronsUpDown, X } from '@/components/icons';
import { api } from '@/api/client';
import { cn } from '@/lib/utils';
import { Button } from '@/components/ui/button';
import { Command, CommandEmpty, CommandGroup, CommandInput, CommandItem, CommandList } from '@/components/ui/command';
import { FormControl, FormDescription, FormField, FormItem, FormLabel, FormMessage } from '@/components/ui/form';
import { Popover, PopoverContent, PopoverTrigger } from '@/components/ui/popover';
import { useDebounced } from './pickers';

export interface ServiceCode {
  code: string;
  description: string;
  item: string;
}

/** "140101" → "14.01.01" */
export function formatServiceCode(code: string | null | undefined): string {
  const digits = (code ?? '').replace(/\D/g, '');
  return digits.length === 6 ? `${digits.slice(0, 2)}.${digits.slice(2, 4)}.${digits.slice(4)}` : digits;
}

/** The code of the list, read by its digits (cached: the list does not change). */
export function useServiceCode(code: string | null | undefined) {
  const digits = (code ?? '').replace(/\D/g, '');
  return useQuery({
    queryKey: ['service-codes', digits],
    queryFn: ({ signal }) => api.get<ServiceCode>(`/utils/service-codes/${digits}`, undefined, { signal }),
    enabled: digits.length === 6,
    staleTime: Infinity,
    retry: false,
  });
}

export function ServiceCodePicker({ id, value, onChange, disabled }: { id?: string; value: string; onChange: (value: string) => void; disabled?: boolean }) {
  const [open, setOpen] = useState(false);
  const [text, setText] = useState('');
  const q = useDebounced(text.trim());
  const query = useQuery({
    queryKey: ['service-codes', 'search', q],
    queryFn: ({ signal }) => api.get<ServiceCode[]>('/utils/service-codes', { q: q || undefined }, { signal }),
    enabled: open,
    staleTime: Infinity,
  });
  const chosen = useServiceCode(value);
  const label = value ? `${formatServiceCode(value)}${chosen.data ? ` – ${chosen.data.description}` : chosen.isError ? ' – fora da lista' : ''}` : 'Nenhum';

  return (
    <div className="flex items-center gap-1">
      <Popover open={open} onOpenChange={setOpen}>
        <PopoverTrigger asChild>
          <Button id={id} type="button" variant="outline" role="combobox" aria-expanded={open} className="w-full min-w-0 justify-between font-normal" disabled={disabled}>
            <span className={cn('truncate', !value && 'text-muted-foreground')}>{label}</span>
            <ChevronsUpDown className="size-4 shrink-0 opacity-50" />
          </Button>
        </PopoverTrigger>
        <PopoverContent className="w-(--radix-popover-trigger-width) min-w-80 p-0" align="start">
          <Command shouldFilter={false}>
            <CommandInput placeholder="Código (14.01) ou palavras do serviço" value={text} onValueChange={setText} />
            <CommandList>
              <CommandEmpty>{query.isFetching ? 'Buscando…' : 'Nenhum código encontrado.'}</CommandEmpty>
              <CommandGroup>
                {(query.data ?? []).map((code) => (
                  <CommandItem
                    key={code.code}
                    value={code.code}
                    onSelect={() => {
                      onChange(code.code);
                      setOpen(false);
                      setText('');
                    }}
                  >
                    <span className="w-16 shrink-0 font-mono text-xs">{formatServiceCode(code.code)}</span>
                    <span className="grow">
                      <span className="line-clamp-2">{code.description}</span>
                      <span className="text-muted-foreground line-clamp-1 text-xs">{code.item}</span>
                    </span>
                    {value === code.code && <Check className="size-4 shrink-0" />}
                  </CommandItem>
                ))}
              </CommandGroup>
            </CommandList>
          </Command>
        </PopoverContent>
      </Popover>
      {value && !disabled && (
        <Button size="icon" type="button" variant="ghost" onClick={() => onChange('')} aria-label="Remover o código">
          <X />
        </Button>
      )}
    </div>
  );
}

/** The picker as a field of a form (the value is the 6 digits, '' = none). */
export function ServiceCodeField<T extends FieldValues>({
  control,
  name,
  label,
  description,
  className,
  disabled,
}: {
  control: Control<T>;
  name: FieldPath<T>;
  label: ReactNode;
  description?: ReactNode;
  className?: string;
  disabled?: boolean;
}) {
  return (
    <FormField
      control={control}
      name={name}
      render={({ field }) => (
        <FormItem className={className}>
          <FormLabel>{label}</FormLabel>
          <FormControl>
            <ServiceCodePicker value={(field.value as string | null) ?? ''} onChange={field.onChange} disabled={disabled} />
          </FormControl>
          {description && <FormDescription>{description}</FormDescription>}
          <FormMessage />
        </FormItem>
      )}
    />
  );
}
