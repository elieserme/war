import { operationId } from '@/shared/operation-id';
import { api } from './client';
import type { NfeImportRequest, NfePreview } from './purchases';

/** One identifier per review. A retry sends it again without persisting the XML in browser storage. */
export function createNfeImport() {
  const id = operationId();
  return (body: NfeImportRequest) =>
    api.post<NonNullable<NfePreview['receipt']>>(
      '/purchase-receipts/import-nfe',
      { ...body, id },
    );
}
