/**
 * The global search (06 §6, components/ui/command.tsx): the pages of the menu, and the
 * partners and products of the API (q=) as the user types. Ctrl+K or / opens it.
 */
import { createContext, ReactNode, useCallback, useContext, useEffect, useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Command as CommandPrimitive } from 'cmdk';
import { FileText, LoaderCircle, Package, UserRound } from '@/components/icons';
import { useNavigate } from 'react-router-dom';
import { api } from '@/api/client';
import { useAuth } from '@/auth/auth-context';
import { menuPages } from '@/config/menu.config';
import { useT } from '@/i18n/i18n';
import { formatCnpj } from '@/shared/documents';
import { formatCpf } from '@/shared/format';
import { Command, CommandEmpty, CommandGroup, CommandInput, CommandItem, CommandList } from '@/components/ui/command';
import { Dialog, DialogContent, DialogTitle } from '@/components/ui/dialog';
import { useErpMenu } from '../use-erp-menu';

const SearchContext = createContext<{ open: () => void }>({ open: () => {} });

export const useSearch = () => useContext(SearchContext);

function useDebounced<T>(value: T, delay = 250): T {
  const [debounced, setDebounced] = useState(value);
  useEffect(() => {
    const timer = setTimeout(() => setDebounced(value), delay);
    return () => clearTimeout(timer);
  }, [value, delay]);
  return debounced;
}

const normalize = (text: string) =>
  text
    .normalize('NFD')
    .replace(/\p{Diacritic}/gu, '')
    .toLowerCase();

interface PartnerHit {
  id: string;
  name: string;
  tradeName?: string | null;
  document?: string | null;
}

interface ProductHit {
  id: string;
  name: string;
  sku?: string | null;
}

function documentLabel(document: string | null | undefined) {
  if (!document) return '';
  return document.length === 11 ? formatCpf(document) : formatCnpj(document);
}

export function SearchProvider({ children }: { children: ReactNode }) {
  const t = useT();
  const navigate = useNavigate();
  const { can, company } = useAuth();
  const { sidebar } = useErpMenu();
  const [opened, setOpened] = useState(false);
  const [text, setText] = useState('');
  const term = useDebounced(text.trim());
  const remote = term.length >= 2;

  const open = useCallback(() => setOpened(true), []);

  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      const typing = event.target instanceof HTMLElement && (event.target.isContentEditable || ['INPUT', 'TEXTAREA', 'SELECT'].includes(event.target.tagName));
      if ((event.key.toLowerCase() === 'k' && (event.ctrlKey || event.metaKey)) || (event.key === '/' && !typing)) {
        event.preventDefault();
        setOpened(true);
      }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, []);

  const pages = useMemo(() => {
    const all = menuPages(sidebar);
    if (!text.trim()) return all.slice(0, 8);
    const wanted = normalize(text.trim());
    return all.filter((page) => normalize(`${page.group ?? ''} ${page.title}`).includes(wanted));
  }, [sidebar, text]);

  const partners = useQuery({
    queryKey: ['search', 'partners', company?.id, term],
    queryFn: ({ signal }) => api.page<PartnerHit>('/partners', { q: term, size: 5, page: 0 }, signal),
    enabled: opened && remote && can('partners.read'),
  });
  const products = useQuery({
    queryKey: ['search', 'products', company?.id, term],
    queryFn: ({ signal }) => api.page<ProductHit>('/products', { q: term, size: 5, page: 0 }, signal),
    enabled: opened && remote && can('products.read'),
  });

  const go = (path: string) => {
    setOpened(false);
    setText('');
    navigate(path);
  };

  const loading = remote && (partners.isFetching || products.isFetching);
  const partnerRows = remote ? (partners.data?.rows ?? []) : [];
  const productRows = remote ? (products.data?.rows ?? []) : [];

  return (
    <SearchContext.Provider value={{ open }}>
      {children}
      <Dialog open={opened} onOpenChange={(value) => { setOpened(value); if (!value) setText(''); }}>
        <DialogContent className="overflow-hidden p-0 shadow-lg sm:max-w-xl">
          <DialogTitle className="sr-only">{t('layout.search')}</DialogTitle>
          <Command shouldFilter={false} className="[&_[cmdk-group-heading]]:px-2 [&_[cmdk-group-heading]]:font-medium [&_[cmdk-group-heading]]:text-muted-foreground [&_[cmdk-item]]:px-2 [&_[cmdk-item]]:py-2.5">
            <CommandInput value={text} onValueChange={setText} placeholder={t('layout.searchPlaceholder')} />
            <CommandList className="max-h-[420px]">
              {loading && (
                <CommandPrimitive.Loading>
                  <div className="flex items-center gap-2 px-4 py-3 text-sm text-muted-foreground">
                    <LoaderCircle className="size-4 animate-spin" /> {t('layout.searching')}
                  </div>
                </CommandPrimitive.Loading>
              )}
              {!loading && <CommandEmpty>{t('layout.searchEmpty')}</CommandEmpty>}
              {pages.length > 0 && (
                <CommandGroup heading={t('layout.searchPages')}>
                  {pages.map((page) => (
                    <CommandItem key={page.path} value={`page:${page.path}`} onSelect={() => go(page.path)}>
                      <FileText className="text-muted-foreground" />
                      <span>{page.title}</span>
                      {page.group && <span className="ms-auto text-xs text-muted-foreground">{page.group}</span>}
                    </CommandItem>
                  ))}
                </CommandGroup>
              )}
              {partnerRows.length > 0 && (
                <CommandGroup heading={t('layout.searchPartners')}>
                  {partnerRows.map((partner) => (
                    <CommandItem key={partner.id} value={`partner:${partner.id}`} onSelect={() => go(`/registry/partners?q=${encodeURIComponent(term)}`)}>
                      <UserRound className="text-muted-foreground" />
                      <span className="truncate">{partner.tradeName || partner.name}</span>
                      <span className="ms-auto text-xs text-muted-foreground">{documentLabel(partner.document)}</span>
                    </CommandItem>
                  ))}
                </CommandGroup>
              )}
              {productRows.length > 0 && (
                <CommandGroup heading={t('layout.searchProducts')}>
                  {productRows.map((product) => (
                    <CommandItem key={product.id} value={`product:${product.id}`} onSelect={() => go(`/registry/products?q=${encodeURIComponent(term)}`)}>
                      <Package className="text-muted-foreground" />
                      <span className="truncate">{product.name}</span>
                      {product.sku && <span className="ms-auto text-xs text-muted-foreground">{product.sku}</span>}
                    </CommandItem>
                  ))}
                </CommandGroup>
              )}
            </CommandList>
          </Command>
        </DialogContent>
      </Dialog>
    </SearchContext.Provider>
  );
}
