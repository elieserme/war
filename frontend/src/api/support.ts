/**
 * The support tickets (04 §15): the types of /support/tickets, the labels, and the checks of the
 * files of a message (the API checks again): up to 5 images or PDF, 10 MB in all (the limit of a request).
 */
import type { Schema } from './types';

export type SupportTicket = Schema<'SupportTicket'>;
export type SupportTicketDetail = Schema<'SupportTicketDetail'>;
export type SupportMessage = Schema<'SupportMessage'>;
export type SupportAttachment = Schema<'SupportAttachment'>;
export type TicketStatus = SupportTicket['status'];
export type TicketCategory = SupportTicket['category'];

/** The status as the company sees it: waiting_user waits for the company to answer. */
export const TICKET_STATUS: Record<TicketStatus, string> = {
  waiting_support: 'Com o suporte',
  waiting_user: 'Aguardando você',
  closed: 'Encerrado',
};

export const TICKET_CATEGORIES: { value: TicketCategory; label: string }[] = [
  { value: 'question', label: 'Dúvida' },
  { value: 'problem', label: 'Problema' },
  { value: 'billing', label: 'Cobrança' },
  { value: 'suggestion', label: 'Sugestão' },
];

export const CATEGORY_LABEL = Object.fromEntries(TICKET_CATEGORIES.map((item) => [item.value, item.label])) as Record<TicketCategory, string>;

export const MAX_FILES = 5;
export const MAX_FILES_BYTES = 10 * 1024 * 1024;
export const FILE_ACCEPT = 'image/jpeg,image/png,image/gif,image/webp,application/pdf';
const FILE_TYPES = FILE_ACCEPT.split(',');

/** Why the files cannot be sent, or null. */
export function filesProblem(files: Pick<File, 'name' | 'size' | 'type'>[]): string | null {
  if (files.length > MAX_FILES) return `Envie no máximo ${MAX_FILES} arquivos.`;
  if (files.reduce((sum, file) => sum + file.size, 0) > MAX_FILES_BYTES) return 'Os arquivos devem somar até 10 MB.';
  for (const file of files) {
    if (file.size === 0) return `${file.name} está vazio.`;
    if (!FILE_TYPES.includes(file.type)) return `${file.name}: envie imagens (JPEG, PNG, GIF ou WebP) ou PDF.`;
  }
  return null;
}

/** The body of a message as multipart/form-data: the text fields, then the files in "files". */
export function messageForm(fields: Record<string, string>, files: File[]): FormData {
  const form = new FormData();
  for (const [name, value] of Object.entries(fields)) form.append(name, value);
  for (const file of files) form.append('files', file, file.name);
  return form;
}

/** Whether a reply of the company is still taken: open, or closed within the days to reopen. */
export function canReply(ticket: Pick<SupportTicket, 'status' | 'reopenUntil'>, now = Date.now()): boolean {
  if (ticket.status !== 'closed') return true;
  return !!ticket.reopenUntil && new Date(ticket.reopenUntil).getTime() > now;
}

/** 1.2 MB, 340 KB, 12 B. */
export function formatSize(bytes: number): string {
  if (bytes >= 1024 * 1024) return `${(bytes / (1024 * 1024)).toLocaleString('pt-BR', { maximumFractionDigits: 1 })} MB`;
  if (bytes >= 1024) return `${Math.round(bytes / 1024)} KB`;
  return `${bytes} B`;
}
