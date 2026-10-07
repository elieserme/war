/** Extract the `message` of a react-hook-form field error. */
export const fieldErrorMessage = (fieldError: unknown): string | undefined => {
  if (fieldError && typeof fieldError === "object" && "message" in fieldError) {
    const message = (fieldError as { message?: unknown }).message;
    return typeof message === "string" ? message : undefined;
  }
  return undefined;
};

/**
 * Extract the `message` of a react-hook-form field error nested inside a
 * field array, e.g. `errors.models[0].name`.
 */
export const arrayFieldErrorMessage = (
  arrayFieldErrors: unknown,
  index: number,
  name: string,
): string | undefined => {
  const entries = arrayFieldErrors as
    | Record<number, Record<string, unknown> | undefined>
    | undefined;
  return fieldErrorMessage(entries?.[index]?.[name]);
};