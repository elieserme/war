/**
 * The images of a product (02 §9.3): the main one (PUT/DELETE /products/{id}/image, the image of
 * the lists and the PDV) and the gallery (POST /products/{id}/images, one per file, DELETE and
 * PUT /images/order).
 */
import { useRef, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ArrowLeft, ArrowRight, ImagePlus, LoaderCircle, Trash2 } from 'lucide-react';
import { toast } from 'sonner';
import { api, errorMessage } from '@/api/client';
import { useAuth } from '@/auth/auth-context';
import { Button } from '@/components/ui/button';
import { Skeleton } from '@/components/ui/skeleton';
import { useConfirm } from '@/components/erp/confirm-dialog';
import { SafeImage } from '@/components/erp/safe-image';
import type { Product, ProductImage } from './product-model';

const ACCEPT = 'image/jpeg,image/png,image/webp';

/** The main image: replaced by an upload, removed by DELETE. */
function MainImage({ product, editable, onChange }: { product: Product; editable: boolean; onChange: () => void }) {
  const confirm = useConfirm();
  const input = useRef<HTMLInputElement>(null);
  const upload = useMutation({
    mutationFn: (file: File) => {
      const body = new FormData();
      body.append('file', file);
      return api.put(`/products/${product.id}/image`, body);
    },
    onSuccess: () => {
      toast.success('Imagem principal atualizada.');
      onChange();
    },
    onError: (e) => toast.error(errorMessage(e)),
    onSettled: () => {
      if (input.current) input.current.value = '';
    },
  });
  const remove = () =>
    confirm({
      title: 'Remover a imagem principal?',
      confirmLabel: 'Remover',
      destructive: true,
      action: () => api.delete(`/products/${product.id}/image`),
    }).then((done) => done && onChange());

  return (
    <div className="flex flex-wrap items-center gap-5">
      {product.imageThumbUrl ? (
        <SafeImage src={product.imageThumbUrl} className="size-32 rounded-lg border border-border object-cover" />
      ) : (
        <span className="flex size-32 items-center justify-center rounded-lg border border-dashed border-input text-muted-foreground">
          <ImagePlus className="size-8" />
        </span>
      )}
      <div className="space-y-2">
        <div className="text-sm font-medium text-mono">Imagem principal</div>
        <p className="max-w-sm text-xs text-muted-foreground">Aparece nas listas, no PDV e nos documentos. JPEG, PNG ou WebP.</p>
        {editable && (
          <div className="flex gap-2">
            <Button type="button" variant="outline" size="sm" onClick={() => input.current?.click()} disabled={upload.isPending}>
              {upload.isPending ? <LoaderCircle className="animate-spin" /> : <ImagePlus />}
              {product.imageThumbUrl ? 'Trocar' : 'Enviar'}
            </Button>
            {product.imageThumbUrl && (
              <Button type="button" variant="ghost" size="sm" onClick={remove}>
                <Trash2 /> Remover
              </Button>
            )}
            <input ref={input} type="file" accept={ACCEPT} hidden aria-label="Imagem principal" onChange={(event) => event.target.files?.[0] && upload.mutate(event.target.files[0])} />
          </div>
        )}
      </div>
    </div>
  );
}

export function ProductImages({ product }: { product: Product }) {
  const productId = product.id;
  const { can, company } = useAuth();
  const confirm = useConfirm();
  const queryClient = useQueryClient();
  const input = useRef<HTMLInputElement>(null);
  const [uploading, setUploading] = useState(0);
  const editable = can('products.update');
  const key = ['products', company?.id, productId, 'images'];

  const query = useQuery({
    queryKey: key,
    queryFn: ({ signal }) => api.get<ProductImage[]>(`/products/${productId}/images`, undefined, { signal }),
  });
  const images = [...(query.data ?? [])].sort((a, b) => a.sortOrder - b.sortOrder);

  const refresh = () => queryClient.invalidateQueries({ queryKey: key });
  // The main image is in the product (its page and the lists)
  const refreshProduct = () => queryClient.invalidateQueries({ queryKey: ['products', company?.id] });

  async function upload(files: FileList | null) {
    if (!files?.length) return;
    const list = [...files];
    setUploading(list.length);
    for (const file of list) {
      const body = new FormData();
      body.append('file', file);
      try {
        await api.post(`/products/${productId}/images`, body);
      } catch (e) {
        toast.error(`${file.name}: ${errorMessage(e)}`);
      }
      setUploading((count) => count - 1);
    }
    refresh();
    if (input.current) input.current.value = '';
  }

  const order = useMutation({
    mutationFn: (ids: string[]) => api.put(`/products/${productId}/images/order`, { imageIds: ids }),
    onSuccess: refresh,
  });

  const move = (index: number, delta: number) => {
    const ids = images.map((image) => image.id);
    const [moved] = ids.splice(index, 1);
    ids.splice(index + delta, 0, moved);
    order.mutate(ids);
  };

  const remove = (image: ProductImage) =>
    confirm({
      title: 'Excluir esta imagem?',
      confirmLabel: 'Excluir',
      destructive: true,
      action: () => api.delete(`/products/${productId}/images/${image.id}`),
    }).then((done) => {
      if (done) refresh();
    });

  if (query.isLoading) return <Skeleton className="h-48 w-full" />;

  return (
    <div className="space-y-6">
      <MainImage product={product} editable={editable} onChange={refreshProduct} />
      <div className="space-y-1 border-t border-border pt-5">
        <div className="text-sm font-medium text-mono">Galeria</div>
        <p className="text-xs text-muted-foreground">Mais fotos do produto, na ordem em que aparecem.</p>
      </div>
      {editable && (
        <div
          className="flex flex-col items-center gap-2 rounded-lg border border-dashed border-input p-6 text-center text-sm text-muted-foreground"
          onDragOver={(event) => event.preventDefault()}
          onDrop={(event) => {
            event.preventDefault();
            upload(event.dataTransfer.files);
          }}
        >
          <ImagePlus className="size-8" />
          <span>Arraste as imagens para cá, ou</span>
          <Button type="button" variant="outline" size="sm" onClick={() => input.current?.click()} disabled={uploading > 0}>
            {uploading > 0 ? <LoaderCircle className="animate-spin" /> : <ImagePlus />}
            {uploading > 0 ? `Enviando ${uploading}…` : 'Escolher arquivos'}
          </Button>
          <span className="text-xs">JPEG, PNG ou WebP.</span>
          <input ref={input} type="file" accept={ACCEPT} multiple hidden aria-label="Imagens da galeria" onChange={(event) => upload(event.target.files)} />
        </div>
      )}

      {images.length === 0 ? (
        <p className="py-4 text-center text-sm text-muted-foreground">Nenhuma imagem na galeria.</p>
      ) : (
        <ul className="grid grid-cols-2 gap-4 sm:grid-cols-3 lg:grid-cols-5">
          {images.map((image, index) => (
            <li key={image.id} className="group relative overflow-hidden rounded-lg border border-border">
              <SafeImage src={image.thumbUrl} alt={image.altText ?? ''} className="aspect-square w-full object-cover" />
              {editable && (
                <div className="flex items-center justify-between gap-1 border-t border-border bg-background p-1">
                  <div className="flex">
                    <Button type="button" variant="ghost" mode="icon" size="sm" disabled={index === 0 || order.isPending} onClick={() => move(index, -1)} aria-label="Mover para a esquerda">
                      <ArrowLeft />
                    </Button>
                    <Button type="button" variant="ghost" mode="icon" size="sm" disabled={index === images.length - 1 || order.isPending} onClick={() => move(index, 1)} aria-label="Mover para a direita">
                      <ArrowRight />
                    </Button>
                  </div>
                  <Button type="button" variant="ghost" mode="icon" size="sm" onClick={() => remove(image)} aria-label="Excluir a imagem">
                    <Trash2 />
                  </Button>
                </div>
              )}
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}
