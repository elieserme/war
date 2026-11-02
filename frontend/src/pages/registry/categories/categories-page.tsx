/**
 * Cadastros > Categorias (06 §5): the tree of GET /product-categories/tree, with new (root or
 * child), edit and delete in a dialog. A category cannot move under itself or its children.
 */
import { useMemo, useState } from 'react';
import { zodResolver } from '@hookform/resolvers/zod';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { ChevronRight, FolderTree, LoaderCircle, MoreHorizontal, Pencil, Plus, Trash, Trash2 } from 'lucide-react';
import { useForm } from 'react-hook-form';
import { Link } from 'react-router-dom';
import { toast } from 'sonner';
import { z } from 'zod';
import { api, ApiError } from '@/api/client';
import { Category, CategoryNode, flattenTree, useCategoryTree } from '@/api/registers';
import { useAuth } from '@/auth/auth-context';
import { applyApiErrors } from '@/lib/forms';
import { cn } from '@/lib/utils';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent } from '@/components/ui/card';
import { Dialog, DialogBody, DialogContent, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog';
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuSeparator, DropdownMenuTrigger } from '@/components/ui/dropdown-menu';
import { Form } from '@/components/ui/form';
import { Skeleton } from '@/components/ui/skeleton';
import { useConfirm } from '@/components/erp/confirm-dialog';
import { SelectField, SwitchField, TextareaField, TextField } from '@/components/erp/fields';
import { FormAlert } from '@/components/erp/form-alert';
import { PageToolbar } from '@/layouts/demo6/components/toolbar';

const schema = z.object({
  name: z.string().trim().min(1, 'Informe o nome.').max(255),
  parentId: z.string(),
  description: z.string().max(5000),
  sortOrder: z.string().refine((value) => /^-?\d*$/.test(value), 'Um número inteiro.'),
  active: z.boolean(),
});
type Values = z.infer<typeof schema>;

/** The ids of a node and of everything under it. */
export function subtreeIds(nodes: CategoryNode[], id: string): Set<string> {
  const found = new Set<string>();
  const collect = (node: CategoryNode) => {
    found.add(node.data.id);
    node.children.forEach(collect);
  };
  const walk = (list: CategoryNode[]) =>
    list.forEach((node) => {
      if (node.data.id === id) collect(node);
      else walk(node.children);
    });
  walk(nodes);
  return found;
}

type Editing = { category: Category | null; parentId: string | null };

function CategoryDialog({ editing, tree, onClose }: { editing: Editing; tree: CategoryNode[]; onClose: () => void }) {
  const queryClient = useQueryClient();
  const [error, setError] = useState<string | null>(null);
  const { category } = editing;
  const form = useForm<Values>({
    resolver: zodResolver(schema),
    defaultValues: {
      name: category?.name ?? '',
      parentId: category?.parentId ?? editing.parentId ?? '',
      description: category?.description ?? '',
      sortOrder: String(category?.sortOrder ?? 0),
      active: category?.active ?? true,
    },
  });
  const parents = useMemo(() => {
    const excluded = category ? subtreeIds(tree, category.id) : new Set<string>();
    return flattenTree(tree)
      .filter((item) => !excluded.has(item.id))
      .map((item) => ({ value: item.id, label: item.path }));
  }, [tree, category]);

  const save = useMutation({
    mutationFn: (values: Values) => {
      const body = {
        name: values.name.trim(),
        parentId: values.parentId || null,
        description: values.description.trim() || null,
        sortOrder: Number(values.sortOrder || 0),
        active: values.active,
      };
      return category ? api.put(`/product-categories/${category.id}`, { ...body, id: category.id, slug: category.slug }) : api.post('/product-categories', body);
    },
    onSuccess: () => {
      toast.success(category ? 'Categoria atualizada.' : 'Categoria criada.');
      queryClient.invalidateQueries({ queryKey: ['product-categories'] });
      onClose();
    },
    onError: (e) => {
      if (e instanceof ApiError && e.status === 409 && !e.problem.code) {
        form.setError('name', { type: 'server', message: 'Já existe uma categoria com este nome.' });
        return;
      }
      setError(applyApiErrors(form, e));
    },
  });

  return (
    <Dialog open onOpenChange={(open) => !open && onClose()}>
      <DialogContent className="sm:max-w-lg">
        <Form {...form}>
          <form onSubmit={form.handleSubmit((values) => (setError(null), save.mutate(values)))} noValidate>
            <DialogHeader>
              <DialogTitle>{category ? 'Editar categoria' : 'Nova categoria'}</DialogTitle>
            </DialogHeader>
            <DialogBody className="space-y-4 py-4">
              <FormAlert message={error} onClose={() => setError(null)} />
              <TextField control={form.control} name="name" label="Nome" autoFocus />
              <SelectField control={form.control} name="parentId" label="Dentro de" empty="Nenhuma (categoria principal)" options={parents} />
              <TextareaField control={form.control} name="description" label="Descrição" rows={2} />
              <div className="grid gap-4 sm:grid-cols-2">
                <TextField control={form.control} name="sortOrder" label="Ordem" inputMode="numeric" description="Menor aparece primeiro." />
                <SwitchField control={form.control} name="active" label="Ativa" />
              </div>
            </DialogBody>
            <DialogFooter>
              <Button type="button" variant="outline" onClick={onClose}>
                Cancelar
              </Button>
              <Button type="submit" disabled={save.isPending}>
                {save.isPending && <LoaderCircle className="size-4 animate-spin" />}
                Salvar
              </Button>
            </DialogFooter>
          </form>
        </Form>
      </DialogContent>
    </Dialog>
  );
}

function TreeItem({
  node,
  depth,
  open,
  toggle,
  onEdit,
  onAdd,
  onDelete,
}: {
  node: CategoryNode;
  depth: number;
  open: Set<string>;
  toggle: (id: string) => void;
  onEdit: (category: Category) => void;
  onAdd: (parentId: string) => void;
  onDelete: (category: Category) => void;
}) {
  const { can } = useAuth();
  const { data, children } = node;
  const expanded = open.has(data.id);
  const actions = can('categories.update') || can('categories.create') || can('categories.delete');
  return (
    <li>
      <div className="group flex items-center gap-1 rounded-md py-1.5 pe-2 hover:bg-accent/50" style={{ paddingInlineStart: depth * 24 + 4 }}>
        <Button
          variant="ghost"
          mode="icon"
          size="sm"
          className={cn('size-6', !children.length && 'invisible')}
          onClick={() => toggle(data.id)}
          aria-label={expanded ? `Recolher ${data.name}` : `Expandir ${data.name}`}
          aria-expanded={expanded}
        >
          <ChevronRight className={cn('transition-transform', expanded && 'rotate-90')} />
        </Button>
        <Link to={`/registry/products?categoryId=${data.id}`} className="min-w-0 grow truncate text-sm text-mono hover:text-primary">
          {data.name}
        </Link>
        {children.length > 0 && <span className="text-xs text-muted-foreground">{children.length}</span>}
        {!data.active && (
          <Badge variant="secondary" appearance="light" size="sm">
            Inativa
          </Badge>
        )}
        {actions && (
          <DropdownMenu>
            <DropdownMenuTrigger asChild>
              <Button variant="ghost" mode="icon" size="sm" className="size-7" aria-label={`Ações de ${data.name}`}>
                <MoreHorizontal />
              </Button>
            </DropdownMenuTrigger>
            <DropdownMenuContent align="end">
              {can('categories.update') && (
                <DropdownMenuItem onSelect={() => onEdit(data)}>
                  <Pencil /> Editar
                </DropdownMenuItem>
              )}
              {can('categories.create') && (
                <DropdownMenuItem onSelect={() => onAdd(data.id)}>
                  <Plus /> Nova subcategoria
                </DropdownMenuItem>
              )}
              {can('categories.delete') && (
                <>
                  <DropdownMenuSeparator />
                  <DropdownMenuItem onSelect={() => onDelete(data)} className="text-destructive focus:text-destructive">
                    <Trash2 /> Excluir
                  </DropdownMenuItem>
                </>
              )}
            </DropdownMenuContent>
          </DropdownMenu>
        )}
      </div>
      {expanded && children.length > 0 && (
        <ul>
          {children.map((child) => (
            <TreeItem key={child.data.id} node={child} depth={depth + 1} open={open} toggle={toggle} onEdit={onEdit} onAdd={onAdd} onDelete={onDelete} />
          ))}
        </ul>
      )}
    </li>
  );
}

export function CategoriesPage() {
  const { can } = useAuth();
  const confirm = useConfirm();
  const queryClient = useQueryClient();
  const tree = useCategoryTree();
  const nodes = tree.data ?? [];
  const [open, setOpen] = useState<Set<string>>(new Set());
  const [editing, setEditing] = useState<Editing | null>(null);

  const toggle = (id: string) =>
    setOpen((current) => {
      const next = new Set(current);
      if (next.has(id)) next.delete(id);
      else next.add(id);
      return next;
    });

  const remove = (category: Category) =>
    confirm({
      title: `Excluir ${category.name}?`,
      description: 'A categoria vai para a lixeira. Uma categoria com subcategorias ou produtos não pode ser excluída.',
      confirmLabel: 'Excluir',
      destructive: true,
      action: () =>
        api.delete(`/product-categories/${category.id}`).catch((e) => {
          if (e instanceof ApiError && e.status === 409 && !e.problem.code) throw new ApiError(409, { status: 409, detail: 'A categoria tem subcategorias ou produtos. Mova-os antes de excluir.' });
          throw e;
        }),
    }).then((done) => {
      if (!done) return;
      toast.success('Categoria excluída.');
      queryClient.invalidateQueries({ queryKey: ['product-categories'] });
    });

  const all = flattenTree(nodes);

  return (
    <div className="container pb-5">
      <PageToolbar
        actions={
          <>
            {can('categories.trash') && (
              <Button asChild variant="outline">
                <Link to="/registry/categories/trash">
                  <Trash /> Lixeira
                </Link>
              </Button>
            )}
            {can('categories.create') && (
              <Button onClick={() => setEditing({ category: null, parentId: null })}>
                <Plus /> Nova categoria
              </Button>
            )}
          </>
        }
      />
      <Card>
        <CardContent className="p-3">
          {tree.isLoading ? (
            <Skeleton className="h-60 w-full" />
          ) : nodes.length === 0 ? (
            <div className="flex flex-col items-center gap-2 py-12 text-sm text-muted-foreground">
              <FolderTree className="size-8" /> Nenhuma categoria.
            </div>
          ) : (
            <>
              <div className="flex justify-end gap-2 px-2 pb-2 text-sm">
                <button type="button" className="text-primary hover:underline" onClick={() => setOpen(new Set(all.map((item) => item.id)))}>
                  Expandir tudo
                </button>
                <span className="text-muted-foreground">·</span>
                <button type="button" className="text-primary hover:underline" onClick={() => setOpen(new Set())}>
                  Recolher
                </button>
              </div>
              <ul aria-label="Categorias">
                {nodes.map((node) => (
                  <TreeItem
                    key={node.data.id}
                    node={node}
                    depth={0}
                    open={open}
                    toggle={toggle}
                    onEdit={(category) => setEditing({ category, parentId: category.parentId })}
                    onAdd={(parentId) => {
                      setOpen((current) => new Set(current).add(parentId));
                      setEditing({ category: null, parentId });
                    }}
                    onDelete={remove}
                  />
                ))}
              </ul>
            </>
          )}
        </CardContent>
      </Card>
      {editing && <CategoryDialog editing={editing} tree={nodes} onClose={() => setEditing(null)} />}
    </div>
  );
}
