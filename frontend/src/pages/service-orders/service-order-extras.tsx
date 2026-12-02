/**
 * The questionnaire and the photos of a service order (04 §11.4, 02 §9.4): the questions of the
 * company answered in the form, the answers shown in the order, the photos picked when it is
 * opened (sent by POST /service-orders/{id}/attachments once it exists) and the files of an order.
 */
import { useEffect, useMemo, useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { FileText, ImagePlus, LoaderCircle, Trash2, X } from '@/components/icons';
import { toast } from 'sonner';
import { api, errorMessage } from '@/api/client';
import { useAuth } from '@/auth/auth-context';
import { type AnswerDraft, type ServiceOrderAnswer, type ServiceOrderAttachment, type ServiceOrderQuestion, YES_NO } from '@/api/service-orders';
import { Button } from '@/components/ui/button';
import { Card, CardAction, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { RadioGroup, RadioGroupItem } from '@/components/ui/radio-group';
import { Skeleton } from '@/components/ui/skeleton';
import { useConfirm } from '@/components/erp/confirm-dialog';
import { SafeImage } from '@/components/erp/safe-image';

/** The photos the API takes (02 §9.4): JPEG, PNG or WebP. */
export const PHOTO_TYPES = ['image/jpeg', 'image/png', 'image/webp'];
/** The files an order takes at most (api/internal/serviceorders/attachments.go). */
export const MAX_ATTACHMENTS = 30;

/** The questions to answer, each by its type; the required ones are marked. */
export function QuestionnaireCard({
  questions,
  answers,
  onChange,
  missing,
  error,
}: {
  questions: ServiceOrderQuestion[];
  answers: AnswerDraft;
  onChange: (questionId: string, answer: string) => void;
  /** The ids of the required questions still without an answer, after a try */
  missing: Set<string>;
  error?: string;
}) {
  if (!questions.length) return null;
  return (
    <Card>
      <CardHeader>
        <CardTitle>Questionário</CardTitle>
      </CardHeader>
      <CardContent className="space-y-5">
        {questions.map((question, index) => {
          const id = `question-${question.id}`;
          const value = answers[question.id] ?? '';
          const options = question.answerType === 'yes_no' ? [...YES_NO] : question.options;
          return (
            <div key={question.id} className="space-y-2">
              <div className="flex items-start justify-between gap-2">
                <Label id={`${id}-label`} htmlFor={question.answerType === 'text' ? id : undefined} className="leading-snug">
                  {index + 1}. {question.question}
                  {question.required && (
                    <span className="text-destructive" aria-label="obrigatória">
                      {' '}
                      *
                    </span>
                  )}
                </Label>
                {question.answerType !== 'text' && value && !question.required && (
                  <Button type="button" variant="ghost" size="sm" className="h-6 px-2 text-xs" onClick={() => onChange(question.id, '')}>
                    Limpar
                  </Button>
                )}
              </div>
              {question.answerType === 'text' ? (
                <Input id={id} value={value} maxLength={2000} aria-invalid={missing.has(question.id) || undefined} onChange={(event) => onChange(question.id, event.target.value)} />
              ) : (
                <RadioGroup
                  value={value}
                  onValueChange={(answer) => onChange(question.id, answer)}
                  className="flex flex-wrap gap-x-5 gap-y-2"
                  aria-labelledby={`${id}-label`}
                  aria-invalid={missing.has(question.id) || undefined}
                >
                  {options.map((option) => (
                    <div key={option} className="flex items-center gap-2">
                      <RadioGroupItem value={option} id={`${id}-${option}`} />
                      <Label htmlFor={`${id}-${option}`} className="font-normal">
                        {option}
                      </Label>
                    </div>
                  ))}
                </RadioGroup>
              )}
              {missing.has(question.id) && <p className="text-sm text-destructive">Resposta obrigatória.</p>}
            </div>
          );
        })}
        {error && <p className="text-sm text-destructive">{error}</p>}
      </CardContent>
    </Card>
  );
}

/** The answers of an order, as answered. */
export function AnswersCard({ answers }: { answers: ServiceOrderAnswer[] | undefined }) {
  if (!answers?.length) return null;
  return (
    <Card>
      <CardHeader>
        <CardTitle>Questionário</CardTitle>
      </CardHeader>
      <CardContent>
        <dl className="grid gap-3 text-sm md:grid-cols-2">
          {answers.map((answer) => (
            <div key={answer.id ?? answer.questionId}>
              <dt className="text-muted-foreground">{answer.question}</dt>
              <dd className="font-medium whitespace-pre-line text-foreground">{answer.answer}</dd>
            </div>
          ))}
        </dl>
      </CardContent>
    </Card>
  );
}

/** A photo picked before the order exists. */
export interface PendingPhoto {
  key: string;
  file: File;
  /** object URL of the preview */
  url: string;
}

let sequence = 0;

/** Picks photos (several at once, also from the camera of a phone); they go up after the order is saved. */
export function PhotosCard({ photos, onChange }: { photos: PendingPhoto[]; onChange: (photos: PendingPhoto[]) => void }) {
  const input = useRef<HTMLInputElement>(null);
  const latest = useRef(photos);
  latest.current = photos;
  // The previews are released when the form goes away
  useEffect(() => () => latest.current.forEach((photo) => URL.revokeObjectURL(photo.url)), []);

  const add = (files: FileList | null) => {
    const picked = [...(files ?? [])];
    const refused = picked.filter((file) => !PHOTO_TYPES.includes(file.type));
    if (refused.length) toast.error(`${refused.map((file) => file.name).join(', ')}: envie fotos JPEG, PNG ou WebP.`);
    const room = MAX_ATTACHMENTS - photos.length;
    const accepted = picked.filter((file) => PHOTO_TYPES.includes(file.type));
    if (accepted.length > room) toast.error(`Uma OS tem no máximo ${MAX_ATTACHMENTS} anexos.`);
    const added = accepted.slice(0, Math.max(room, 0)).map((file) => ({ key: `photo-${++sequence}`, file, url: URL.createObjectURL(file) }));
    if (added.length) onChange([...photos, ...added]);
    if (input.current) input.current.value = '';
  };
  const remove = (key: string) => {
    const photo = photos.find((item) => item.key === key);
    if (photo) URL.revokeObjectURL(photo.url);
    onChange(photos.filter((item) => item.key !== key));
  };

  return (
    <Card>
      <CardHeader>
        <CardTitle>Fotos</CardTitle>
        <CardAction>
          <Button type="button" variant="outline" size="sm" onClick={() => input.current?.click()} disabled={photos.length >= MAX_ATTACHMENTS}>
            <ImagePlus /> Adicionar fotos
          </Button>
        </CardAction>
      </CardHeader>
      <CardContent>
        <input ref={input} type="file" accept={PHOTO_TYPES.join(',')} multiple hidden aria-label="Fotos do equipamento" onChange={(event) => add(event.target.files)} />
        {photos.length === 0 ? (
          <button
            type="button"
            onClick={() => input.current?.click()}
            className="flex w-full flex-col items-center justify-center gap-2 rounded-lg border border-dashed border-input py-8 text-sm text-muted-foreground hover:bg-accent/40"
          >
            <ImagePlus className="size-7" />
            Fotos do equipamento na entrada (várias de uma vez). Enviadas ao abrir a OS.
          </button>
        ) : (
          <ul className="grid grid-cols-3 gap-3 sm:grid-cols-4 md:grid-cols-6" aria-label="Fotos escolhidas">
            {photos.map((photo) => (
              <li key={photo.key} className="group relative">
                <img src={photo.url} alt={photo.file.name} className="aspect-square w-full rounded-lg border border-border object-cover" />
                <Button
                  type="button"
                  variant="secondary"
                  size="icon-sm"
                  className="absolute end-1 top-1 opacity-90"
                  aria-label={`Tirar ${photo.file.name}`}
                  onClick={() => remove(photo.key)}
                >
                  <X />
                </Button>
              </li>
            ))}
          </ul>
        )}
      </CardContent>
    </Card>
  );
}

/** Sends the photos (or PDFs) to the order, one by one; answers the ones that failed, with why. */
export async function uploadPhotos(orderId: string, photos: PendingPhoto[], onSent?: (sent: number) => void): Promise<string[]> {
  const failed: string[] = [];
  let sent = 0;
  for (const photo of photos) {
    const body = new FormData();
    body.append('file', photo.file, photo.file.name);
    body.append('kind', photo.file.type === 'application/pdf' ? 'document' : 'photo');
    body.append('fileName', photo.file.name);
    try {
      await api.post(`/service-orders/${orderId}/attachments`, body);
    } catch (error) {
      failed.push(`${photo.file.name}: ${errorMessage(error)}`);
    }
    onSent?.(++sent);
  }
  return failed;
}

/** The photos and PDFs of an order: seen, added (several at once) and removed while it can change. */
export function AttachmentsCard({ orderId, editable }: { orderId: string; editable: boolean }) {
  const { can, company } = useAuth();
  const confirm = useConfirm();
  const queryClient = useQueryClient();
  const input = useRef<HTMLInputElement>(null);
  const [uploading, setUploading] = useState(0);
  const key = useMemo(() => ['service-orders', company?.id, orderId, 'attachments'], [company?.id, orderId]);
  const query = useQuery({
    queryKey: key,
    queryFn: ({ signal }) => api.get<ServiceOrderAttachment[]>(`/service-orders/${orderId}/attachments`, undefined, { signal }),
  });
  const files = query.data ?? [];
  const changeable = editable && can('service_orders.update');

  const add = async (list: FileList | null) => {
    const picked = [...(list ?? [])].filter((file) => [...PHOTO_TYPES, 'application/pdf'].includes(file.type));
    if (!picked.length) return;
    setUploading(picked.length);
    const failed = await uploadPhotos(
      orderId,
      picked.map((file) => ({ key: file.name, file, url: '' })),
      (sent) => setUploading(picked.length - sent),
    );
    failed.forEach((message) => toast.error(message));
    if (input.current) input.current.value = '';
    queryClient.invalidateQueries({ queryKey: key });
  };
  const remove = (file: ServiceOrderAttachment) =>
    confirm({
      title: `Remover ${file.fileName}?`,
      confirmLabel: 'Remover',
      destructive: true,
      action: () => api.delete(`/service-orders/${orderId}/attachments/${file.id}`),
    }).then((done) => {
      if (done) void queryClient.invalidateQueries({ queryKey: key });
    });

  if (!query.isLoading && !files.length && !changeable) return null;
  return (
    <Card>
      <CardHeader>
        <CardTitle>Fotos e anexos</CardTitle>
        {changeable && (
          <CardAction>
            <Button type="button" variant="outline" size="sm" onClick={() => input.current?.click()} disabled={uploading > 0 || files.length >= MAX_ATTACHMENTS}>
              {uploading > 0 ? <LoaderCircle className="animate-spin" /> : <ImagePlus />} Adicionar
            </Button>
            <input
              ref={input}
              type="file"
              accept={[...PHOTO_TYPES, 'application/pdf'].join(',')}
              multiple
              hidden
              aria-label="Anexar fotos ou PDFs"
              onChange={(event) => void add(event.target.files)}
            />
          </CardAction>
        )}
      </CardHeader>
      <CardContent>
        {query.isLoading ? (
          <Skeleton className="h-24" />
        ) : query.error ? (
          <p className="text-sm text-destructive">{errorMessage(query.error)}</p>
        ) : files.length === 0 ? (
          <p className="py-2 text-center text-sm text-muted-foreground">Nenhuma foto ou anexo.</p>
        ) : (
          <ul className="grid grid-cols-3 gap-3 sm:grid-cols-4 md:grid-cols-6" aria-label="Anexos da OS">
            {files.map((file) => (
              <li key={file.id} className="relative">
                <a href={file.url} target="_blank" rel="noreferrer" title={file.description ?? file.fileName} className="block">
                  {file.thumbUrl ? (
                    <SafeImage src={file.thumbUrl} alt={file.fileName} className="aspect-square w-full rounded-lg border border-border object-cover" />
                  ) : (
                    <span className="flex aspect-square w-full flex-col items-center justify-center gap-1 rounded-lg border border-border p-2 text-center text-xs break-all text-muted-foreground">
                      <FileText className="size-6" />
                      {file.fileName}
                    </span>
                  )}
                </a>
                {changeable && (
                  <Button type="button" variant="secondary" size="icon-sm" className="absolute end-1 top-1 opacity-90" aria-label={`Remover ${file.fileName}`} onClick={() => remove(file)}>
                    <Trash2 />
                  </Button>
                )}
              </li>
            ))}
          </ul>
        )}
      </CardContent>
    </Card>
  );
}
