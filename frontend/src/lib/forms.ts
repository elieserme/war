import type { FieldValues, Path, UseFormReturn } from 'react-hook-form';
import { ApiError, errorMessage } from '@/api/client';

/**
 * Puts the errors of a 422 on the fields of the form (06 §10) and returns the message for the
 * alert of the form: null when every error found its field.
 *
 * fields maps a path of the API ("company.address.zipCode") to the field of the form; a path
 * without an entry lands on the field of the same name, when the form has it.
 */
export function applyApiErrors<T extends FieldValues>(
  form: UseFormReturn<T>,
  error: unknown,
  fields: Record<string, Path<T>> = {},
): string | null {
  if (!(error instanceof ApiError) || error.status !== 422 || !error.problem.errors) {
    return errorMessage(error);
  }
  const known = new Set(Object.keys(form.getValues()));
  const leftover: string[] = [];
  for (const [apiPath, messages] of Object.entries(error.fieldErrors)) {
    // addresses[0].street (API) → addresses.0.street (react-hook-form)
    const path = apiPath.replace(/\[(\d+)\]/g, '.$1');
    const field = fields[apiPath] ?? fields[path] ?? (known.has(path) || known.has(path.split('.')[0]) ? (path as Path<T>) : undefined);
    if (field) form.setError(field, { type: 'server', message: messages[0] }, { shouldFocus: leftover.length === 0 });
    else leftover.push(...messages);
  }
  return leftover[0] ?? null;
}
