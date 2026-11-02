/**
 * The fields of the forms of the ERP: the FormField of shadcn/ui with label, control and
 * message in one line of JSX. The value of a text field is always a string ('' = empty); the
 * conversion to the body of the API is done by each form (toBody).
 */
import { ReactNode } from 'react';
import type { Control, FieldPath, FieldValues } from 'react-hook-form';
import { cn } from '@/lib/utils';
import { Checkbox } from '@/components/ui/checkbox';
import { FormControl, FormDescription, FormField, FormItem, FormLabel, FormMessage } from '@/components/ui/form';
import { Input } from '@/components/ui/input';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { Switch } from '@/components/ui/switch';
import { Textarea } from '@/components/ui/textarea';

interface Base<T extends FieldValues> {
  control: Control<T>;
  name: FieldPath<T>;
  label: ReactNode;
  description?: ReactNode;
  className?: string;
  disabled?: boolean;
}

export function TextField<T extends FieldValues>({
  control,
  name,
  label,
  description,
  className,
  disabled,
  mask,
  ...input
}: Base<T> & {
  /** Applied while typing (masks.ts). */
  mask?: (text: string) => string;
  placeholder?: string;
  type?: string;
  inputMode?: React.HTMLAttributes<HTMLInputElement>['inputMode'];
  autoComplete?: string;
  autoFocus?: boolean;
  maxLength?: number;
  onBlur?: () => void;
}) {
  return (
    <FormField
      control={control}
      name={name}
      render={({ field }) => (
        <FormItem className={className}>
          <FormLabel>{label}</FormLabel>
          <FormControl>
            <Input
              {...input}
              disabled={disabled}
              name={field.name}
              ref={field.ref}
              value={field.value ?? ''}
              onChange={(event) => field.onChange(mask ? mask(event.target.value) : event.target.value)}
              onBlur={() => {
                field.onBlur();
                input.onBlur?.();
              }}
            />
          </FormControl>
          {description && <FormDescription>{description}</FormDescription>}
          <FormMessage />
        </FormItem>
      )}
    />
  );
}

/** A decimal typed with the comma of pt-BR ("1.234,56"); the value is the text typed. */
export function DecimalField<T extends FieldValues>(props: Base<T> & { placeholder?: string; prefix?: string }) {
  const { prefix, ...rest } = props;
  return (
    <TextField
      {...rest}
      inputMode="decimal"
      placeholder={props.placeholder ?? (prefix ? `${prefix} 0,00` : '0,00')}
      mask={(text) => text.replace(/[^\d.,-]/g, '')}
    />
  );
}

export function TextareaField<T extends FieldValues>({ control, name, label, description, className, disabled, rows = 3 }: Base<T> & { rows?: number }) {
  return (
    <FormField
      control={control}
      name={name}
      render={({ field }) => (
        <FormItem className={className}>
          <FormLabel>{label}</FormLabel>
          <FormControl>
            <Textarea rows={rows} disabled={disabled} {...field} value={field.value ?? ''} />
          </FormControl>
          {description && <FormDescription>{description}</FormDescription>}
          <FormMessage />
        </FormItem>
      )}
    />
  );
}

export interface Option {
  value: string;
  label: string;
}

/** A select; with `empty`, an option that clears the field ('' in the form). */
export function SelectField<T extends FieldValues>({
  control,
  name,
  label,
  description,
  className,
  disabled,
  options,
  empty,
  placeholder,
}: Base<T> & { options: Option[]; empty?: string; placeholder?: string }) {
  const NONE = '__none__';
  return (
    <FormField
      control={control}
      name={name}
      render={({ field }) => (
        <FormItem className={className}>
          <FormLabel>{label}</FormLabel>
          <Select
            value={field.value ? String(field.value) : empty ? NONE : ''}
            onValueChange={(value) => field.onChange(value === NONE ? '' : value)}
            disabled={disabled}
          >
            <FormControl>
              <SelectTrigger ref={field.ref} onBlur={field.onBlur}>
                <SelectValue placeholder={placeholder ?? 'Selecione'} />
              </SelectTrigger>
            </FormControl>
            <SelectContent>
              {empty && <SelectItem value={NONE}>{empty}</SelectItem>}
              {options.map((option) => (
                <SelectItem key={option.value} value={option.value}>
                  {option.label}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
          {description && <FormDescription>{description}</FormDescription>}
          <FormMessage />
        </FormItem>
      )}
    />
  );
}

export function SwitchField<T extends FieldValues>({ control, name, label, description, className, disabled }: Base<T>) {
  return (
    <FormField
      control={control}
      name={name}
      render={({ field }) => (
        <FormItem className={cn('flex flex-row items-center justify-between gap-4 rounded-lg border border-border p-3', className)}>
          <div className="space-y-0.5">
            <FormLabel>{label}</FormLabel>
            {description && <FormDescription>{description}</FormDescription>}
          </div>
          <FormControl>
            <Switch checked={!!field.value} onCheckedChange={field.onChange} disabled={disabled} />
          </FormControl>
        </FormItem>
      )}
    />
  );
}

export function CheckboxField<T extends FieldValues>({ control, name, label, className, disabled }: Base<T>) {
  return (
    <FormField
      control={control}
      name={name}
      render={({ field }) => (
        <FormItem className={cn('flex flex-row items-center gap-2 space-y-0', className)}>
          <FormControl>
            <Checkbox checked={!!field.value} onCheckedChange={(checked) => field.onChange(checked === true)} disabled={disabled} />
          </FormControl>
          <FormLabel className="cursor-pointer font-normal">{label}</FormLabel>
        </FormItem>
      )}
    />
  );
}

/** A titled block of a form page. */
export function FormSection({ title, description, children, action }: { title: ReactNode; description?: ReactNode; children: ReactNode; action?: ReactNode }) {
  return (
    <section className="grid gap-5 border-b border-border py-6 first:pt-0 last:border-b-0 lg:grid-cols-[240px_1fr]">
      <div className="space-y-1">
        <h2 className="text-base font-semibold text-foreground">{title}</h2>
        {description && <p className="text-sm text-muted-foreground">{description}</p>}
        {action}
      </div>
      <div className="grid content-start gap-4 sm:grid-cols-2">{children}</div>
    </section>
  );
}
