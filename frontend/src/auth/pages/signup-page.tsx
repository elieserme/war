import { useEffect, useRef, useState } from 'react';
import { zodResolver } from '@hookform/resolvers/zod';
import { Building2, Check, LoaderCircle, MapPin, UserRound } from '@/components/icons';
import { useForm, type FieldPath } from 'react-hook-form';
import { Link, useNavigate, useSearchParams } from 'react-router-dom';
import { z } from 'zod';
import { api } from '@/api/client';
import type { CnpjLookup, SignUpRequest, TaxRegime } from '@/api/types';
import { useT } from '@/i18n/i18n';
import { applyApiErrors } from '@/lib/forms';
import { STATES, TAX_REGIMES } from '@/shared/brazil';
import { isValidCnpj, normalizeCnpj } from '@/shared/documents';
import { maskCep, maskCnpj, maskPhone } from '@/shared/masks';
import { cnpjSchema, digits, emailSchema, newPasswordSchema, passwordSchema, phoneSchema } from '@/shared/schemas';
import { Button } from '@/components/ui/button';
import { Checkbox } from '@/components/ui/checkbox';
import { Form, FormControl, FormDescription, FormField, FormItem, FormLabel, FormMessage } from '@/components/ui/form';
import { Input } from '@/components/ui/input';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { FormAlert } from '@/components/erp/form-alert';
import { PasswordInput, PasswordStrength } from '@/components/erp/password-input';
import { useAuth } from '../auth-context';

const required = (message: string) => z.string().trim().min(1, message);

const schema = z
  .object({
    // 1. Empresa
    cnpj: z.string().refine((value) => isValidCnpj(normalizeCnpj(value)), 'CNPJ inválido.'),
    legalName: required('Informe a razão social.').max(255),
    tradeName: required('Informe o nome fantasia.').max(255),
    taxRegime: z.enum(['mei', 'simples_nacional', 'simples_excesso', 'lucro_presumido', 'lucro_real']),
    stateRegistration: z.string().max(255),
    companyEmail: z.union([z.literal(''), emailSchema]),
    companyPhone: phoneSchema,
    // 2. Endereço
    zipCode: z.string().refine((value) => digits(value).length === 8, 'CEP inválido.'),
    street: required('Informe o logradouro.').max(255),
    number: z.string().max(255),
    complement: z.string().max(255),
    district: required('Informe o bairro.').max(255),
    city: required('Informe a cidade.').max(255),
    cityIbgeCode: z.string(),
    state: z.string().refine((value) => (STATES as readonly string[]).includes(value), 'Informe a UF.'),
    // 3. Seus dados
    name: required('Informe seu nome.').max(255),
    email: emailSchema,
    phone: phoneSchema,
    password: passwordSchema,
    confirmation: z.string(),
    acceptTerms: z.boolean().refine(Boolean, 'É preciso aceitar os termos de uso.'),
  })
  .superRefine((value, ctx) => {
    const result = newPasswordSchema(() => value.email).safeParse({
      password: value.password,
      confirmation: value.confirmation,
    });
    if (!result.success) {
      for (const issue of result.error.issues) ctx.addIssue({ ...issue, code: 'custom', message: issue.message });
    }
  });

type Values = z.input<typeof schema>;

const STEPS: { title: 'auth.signup.steps.company' | 'auth.signup.steps.address' | 'auth.signup.steps.user'; icon: typeof Building2; fields: FieldPath<Values>[] }[] = [
  {
    title: 'auth.signup.steps.company',
    icon: Building2,
    fields: ['cnpj', 'legalName', 'tradeName', 'taxRegime', 'stateRegistration', 'companyEmail', 'companyPhone'],
  },
  {
    title: 'auth.signup.steps.address',
    icon: MapPin,
    fields: ['zipCode', 'street', 'number', 'complement', 'district', 'city', 'state'],
  },
  {
    title: 'auth.signup.steps.user',
    icon: UserRound,
    fields: ['name', 'email', 'phone', 'password', 'confirmation', 'acceptTerms'],
  },
];

/** The fields of the API (the paths of a 422) as the fields of this form. */
const API_FIELDS: Record<string, FieldPath<Values>> = {
  'company.cnpj': 'cnpj',
  'company.legalName': 'legalName',
  'company.tradeName': 'tradeName',
  'company.taxRegime': 'taxRegime',
  'company.stateRegistration': 'stateRegistration',
  'company.email': 'companyEmail',
  'company.phone': 'companyPhone',
  'company.address.zipCode': 'zipCode',
  'company.address.street': 'street',
  'company.address.number': 'number',
  'company.address.complement': 'complement',
  'company.address.district': 'district',
  'company.address.city': 'city',
  'company.address.state': 'state',
  'user.name': 'name',
  'user.email': 'email',
  'user.phone': 'phone',
  'user.password': 'password',
  'user.acceptTerms': 'acceptTerms',
};

function stepOf(field: string): number {
  const index = STEPS.findIndex((step) => step.fields.includes(field as FieldPath<Values>));
  return index < 0 ? STEPS.length : index + 1;
}

export function toSignUpRequest(values: Values): SignUpRequest {
  const optional = (value: string) => (value.trim() ? value.trim() : undefined);
  return {
    user: {
      name: values.name.trim(),
      email: values.email.trim(),
      password: values.password,
      phone: optional(digits(values.phone)),
      acceptTerms: values.acceptTerms,
    },
    company: {
      cnpj: cnpjSchema.parse(values.cnpj),
      legalName: values.legalName.trim(),
      tradeName: values.tradeName.trim(),
      taxRegime: values.taxRegime as TaxRegime,
      stateRegistration: optional(values.stateRegistration),
      email: optional(values.companyEmail),
      phone: optional(digits(values.companyPhone)),
      address: {
        zipCode: digits(values.zipCode),
        street: values.street.trim(),
        number: optional(values.number),
        complement: optional(values.complement),
        district: values.district.trim(),
        city: values.city.trim(),
        cityIbgeCode: values.cityIbgeCode,
        state: values.state,
      },
    },
  };
}

/**
 * The blur of a field validates it (mode onTouched), but not while it is still empty: the error
 * that appeared then pushed the page down under the pointer, so a click on a link (Entrar) that
 * took the focus from the field landed elsewhere and did nothing. Next and submit still check
 * the empty fields.
 */
function blurIfFilled(field: { value: unknown; onBlur: () => void }) {
  return () => {
    if (String(field.value ?? '').trim()) field.onBlur();
  };
}

/** Criar conta: Empresa → Endereço → Seus dados (06 §5). */
const REFERRAL_KEY = 'decisao.referralCode';

/** The referral code of the link, or the one kept from an earlier visit in this session. */
export function useReferralCode(fromLink: string | null): string | null {
  const [code] = useState(() => {
    const given = fromLink?.trim().slice(0, 30) || null;
    try {
      if (given) sessionStorage.setItem(REFERRAL_KEY, given);
      return given ?? sessionStorage.getItem(REFERRAL_KEY);
    } catch {
      return given;
    }
  });
  return code;
}

export function SignUpPage() {
  const t = useT();
  const navigate = useNavigate();
  // The e-mail typed on the website ("Começar": /auth/signup?email=)
  const [params] = useSearchParams();
  // The partner's referral link (?ref=CODE, 10 §3.5): kept for the session, in case the visitor
  // goes away and comes back to the signup without it
  const referralCode = useReferralCode(params.get('ref'));
  const { register } = useAuth();
  const [step, setStep] = useState(1);
  const [error, setError] = useState<string | null>(null);
  const [lookingUp, setLookingUp] = useState<'cnpj' | 'cep' | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  const form = useForm<Values>({
    resolver: zodResolver(schema),
    mode: 'onTouched',
    defaultValues: {
      cnpj: '',
      legalName: '',
      tradeName: '',
      taxRegime: 'simples_nacional',
      stateRegistration: '',
      companyEmail: '',
      companyPhone: '',
      zipCode: '',
      street: '',
      number: '',
      complement: '',
      district: '',
      city: '',
      cityIbgeCode: '',
      state: '',
      name: '',
      email: params.get('email')?.trim().slice(0, 254) ?? '',
      phone: '',
      password: '',
      confirmation: '',
      acceptTerms: false,
    },
  });

  /** Fills the empty fields only: what the user typed stays. */
  const fill = (values: Partial<Record<FieldPath<Values>, string | null | undefined>>) => {
    for (const [field, value] of Object.entries(values) as [FieldPath<Values>, string | null | undefined][]) {
      if (value && !String(form.getValues(field) ?? '').trim()) {
        form.setValue(field, value, { shouldValidate: true });
      }
    }
  };

  const fillAddress = (address: { zipCode?: string; street?: string; number?: string; complement?: string; district?: string; city?: string; cityIbgeCode?: string; state?: string } | null) => {
    if (!address) return;
    fill({
      zipCode: address.zipCode ? maskCep(address.zipCode) : undefined,
      street: address.street,
      number: address.number,
      complement: address.complement,
      district: address.district,
      city: address.city,
      state: address.state,
    });
    if (address.cityIbgeCode && (!form.getValues('city') || form.getValues('city') === address.city)) {
      form.setValue('cityIbgeCode', address.cityIbgeCode);
    }
  };

  // The CNPJ, once valid, brings the name, contact and address of the company (BrasilAPI)
  const cnpj = normalizeCnpj(form.watch('cnpj'));
  const lookedUpCnpj = useRef('');
  useEffect(() => {
    if (!isValidCnpj(cnpj) || lookedUpCnpj.current === cnpj || !/^\d{14}$/.test(cnpj)) return;
    lookedUpCnpj.current = cnpj;
    setLookingUp('cnpj');
    api
      .get<CnpjLookup>(`/utils/cnpj/${cnpj}`, undefined, { auth: false })
      .then((found) => {
        fill({
          legalName: found.legalName,
          tradeName: found.tradeName || found.legalName,
          companyEmail: found.email?.toLowerCase(),
          companyPhone: found.phone ? maskPhone(found.phone) : undefined,
        });
        fillAddress(found.address as Parameters<typeof fillAddress>[0]);
        setNotice(t('auth.signup.cnpjFound'));
      })
      .catch(() => setNotice(null))
      .finally(() => setLookingUp(null));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [cnpj]);

  // The CEP brings the street, district, city (and its IBGE code) and the UF
  const zipCode = digits(form.watch('zipCode'));
  const lookedUpCep = useRef('');
  useEffect(() => {
    if (zipCode.length !== 8 || lookedUpCep.current === zipCode) return;
    lookedUpCep.current = zipCode;
    setLookingUp('cep');
    api
      .get<{ street: string; district: string; city: string; cityIbgeCode: string; state: string }>(
        `/utils/cep/${zipCode}`,
        undefined,
        { auth: false },
      )
      .then((found) => {
        // A new CEP replaces the address of the previous one
        form.setValue('street', found.street ?? '', { shouldValidate: !!found.street });
        form.setValue('district', found.district ?? '', { shouldValidate: !!found.district });
        form.setValue('city', found.city, { shouldValidate: true });
        form.setValue('state', found.state, { shouldValidate: true });
        form.setValue('cityIbgeCode', found.cityIbgeCode ?? '');
      })
      .catch(() => form.setError('zipCode', { type: 'server', message: t('auth.signup.cepNotFound') }))
      .finally(() => setLookingUp(null));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [zipCode]);

  async function next() {
    const valid = await form.trigger(STEPS[step - 1].fields, { shouldFocus: true });
    if (valid) setStep(step + 1);
  }

  async function onSubmit(values: Values) {
    setError(null);
    try {
      await register({ ...toSignUpRequest(values), ...(referralCode ? { referralCode } : {}) });
      navigate('/', { replace: true });
    } catch (e) {
      setError(applyApiErrors(form, e, API_FIELDS));
      // Back to the first step with an error
      const fields = Object.keys(form.formState.errors);
      if (fields.length) setStep(Math.min(...fields.map(stepOf)));
    }
  }

  const busy = form.formState.isSubmitting;

  const text = (name: FieldPath<Values>, label: string, props: React.ComponentProps<typeof Input> = {}, mask?: (value: string) => string, description?: string) => (
    <FormField
      control={form.control}
      name={name}
      render={({ field }) => (
        <FormItem>
          <FormLabel>{label}</FormLabel>
          <FormControl>
            <Input
              {...props}
              {...field}
              value={String(field.value ?? '')}
              onChange={(event) => field.onChange(mask ? mask(event.target.value) : event.target.value)}
              onBlur={blurIfFilled(field)}
            />
          </FormControl>
          {description && <FormDescription>{description}</FormDescription>}
          <FormMessage />
        </FormItem>
      )}
    />
  );

  return (
    <Form {...form}>
      <form onSubmit={form.handleSubmit(onSubmit)} className="block w-full space-y-5" noValidate>
        <div className="space-y-1 text-center">
          <h1 className="text-2xl font-semibold tracking-tight">{t('auth.signup.title')}</h1>
          <p className="text-sm text-muted-foreground">{t('auth.signup.subtitle')}</p>
        </div>

        <ol className="flex items-start gap-2" aria-label={t('auth.signup.title')}>
          {STEPS.map((item, index) => {
            const number = index + 1;
            const state = step > number ? 'completed' : step === number ? 'active' : 'inactive';
            return (
              <li key={item.title} className="relative flex flex-1 flex-col items-start gap-2">
                <button
                  type="button"
                  className="flex flex-col items-start gap-2 text-start disabled:cursor-default"
                  disabled={number >= step}
                  onClick={() => setStep(number)}
                  aria-current={state === 'active' ? 'step' : undefined}
                >
                  <span
                    data-state={state}
                    className="flex size-7 items-center justify-center rounded-full bg-muted text-muted-foreground data-[state=active]:bg-primary data-[state=active]:text-primary-foreground data-[state=completed]:bg-emerald-500 data-[state=completed]:text-white"
                  >
                    {state === 'completed' ? <Check className="size-3.5" /> : <item.icon className="size-3.5" />}
                  </span>
                  <span className="text-xs font-medium">{t(item.title)}</span>
                </button>
                {index < STEPS.length - 1 && (
                  <span aria-hidden data-state={state} className="absolute start-9 end-0 top-3.5 h-px bg-border data-[state=completed]:bg-emerald-500" />
                )}
              </li>
            );
          })}
        </ol>

        <FormAlert message={error} onClose={() => setError(null)} />

        {step === 1 && (
          <div className="grid gap-4 sm:grid-cols-2">
            <div className="sm:col-span-2">
              {text('cnpj', t('auth.signup.fields.cnpj'), { autoFocus: true, inputMode: 'text', placeholder: '00.000.000/0000-00' }, maskCnpj,
                lookingUp === 'cnpj' ? t('auth.signup.cnpjLookingUp') : (notice ?? t('auth.signup.cnpjHint')))}
            </div>
            <div className="sm:col-span-2">{text('legalName', t('auth.signup.fields.legalName'), { autoComplete: 'organization' })}</div>
            <div className="sm:col-span-2">{text('tradeName', t('auth.signup.fields.tradeName'))}</div>
            <FormField
              control={form.control}
              name="taxRegime"
              render={({ field }) => (
                <FormItem>
                  <FormLabel>{t('auth.signup.fields.taxRegime')}</FormLabel>
                  <Select value={field.value} onValueChange={field.onChange}>
                    <FormControl>
                      <SelectTrigger>
                        <SelectValue />
                      </SelectTrigger>
                    </FormControl>
                    <SelectContent>
                      {TAX_REGIMES.map((regime) => (
                        <SelectItem key={regime.value} value={regime.value}>
                          {regime.label}
                        </SelectItem>
                      ))}
                    </SelectContent>
                  </Select>
                  <FormMessage />
                </FormItem>
              )}
            />
            {text('stateRegistration', t('auth.signup.fields.stateRegistration'), { placeholder: t('auth.signup.fields.stateRegistrationPlaceholder') })}
            {text('companyEmail', t('auth.signup.fields.companyEmail'), { type: 'email' })}
            {text('companyPhone', t('auth.signup.fields.companyPhone'), { inputMode: 'tel', placeholder: '(11) 3333-4444' }, maskPhone)}
          </div>
        )}

        {step === 2 && (
          <div className="grid gap-4 sm:grid-cols-6">
            <div className="sm:col-span-2">
              {text('zipCode', t('auth.signup.fields.zipCode'), { autoFocus: true, inputMode: 'numeric', autoComplete: 'postal-code', placeholder: '00000-000' }, maskCep,
                lookingUp === 'cep' ? t('auth.signup.cepLookingUp') : undefined)}
            </div>
            <div className="sm:col-span-4">{text('street', t('auth.signup.fields.street'), { autoComplete: 'address-line1' })}</div>
            <div className="sm:col-span-2">{text('number', t('auth.signup.fields.number'), { placeholder: 'S/N' })}</div>
            <div className="sm:col-span-4">{text('complement', t('auth.signup.fields.complement'), { autoComplete: 'address-line2' })}</div>
            <div className="sm:col-span-3">{text('district', t('auth.signup.fields.district'))}</div>
            <div className="sm:col-span-2">
              <FormField
                control={form.control}
                name="city"
                render={({ field }) => (
                  <FormItem>
                    <FormLabel>{t('auth.signup.fields.city')}</FormLabel>
                    <FormControl>
                      <Input
                        {...field}
                        autoComplete="address-level2"
                        onChange={(event) => {
                          // A city typed by hand has no IBGE code of the CEP
                          form.setValue('cityIbgeCode', '');
                          field.onChange(event.target.value);
                        }}
                        onBlur={blurIfFilled(field)}
                      />
                    </FormControl>
                    <FormMessage />
                  </FormItem>
                )}
              />
            </div>
            <div className="sm:col-span-1">
              <FormField
                control={form.control}
                name="state"
                render={({ field }) => (
                  <FormItem>
                    <FormLabel>{t('auth.signup.fields.state')}</FormLabel>
                    <Select value={field.value} onValueChange={field.onChange}>
                      <FormControl>
                        <SelectTrigger aria-label={t('auth.signup.fields.state')}>
                          <SelectValue placeholder="UF" />
                        </SelectTrigger>
                      </FormControl>
                      <SelectContent>
                        {STATES.map((uf) => (
                          <SelectItem key={uf} value={uf}>
                            {uf}
                          </SelectItem>
                        ))}
                      </SelectContent>
                    </Select>
                    <FormMessage />
                  </FormItem>
                )}
              />
            </div>
          </div>
        )}

        {step === 3 && (
          <div className="grid gap-4 sm:grid-cols-2">
            <div className="sm:col-span-2">{text('name', t('auth.signup.fields.name'), { autoFocus: true, autoComplete: 'name' })}</div>
            {text('email', t('auth.fields.email'), { type: 'email', autoComplete: 'email' })}
            {text('phone', t('auth.signup.fields.phone'), { inputMode: 'tel', autoComplete: 'tel', placeholder: '(11) 99999-8888' }, maskPhone)}
            <FormField
              control={form.control}
              name="password"
              render={({ field }) => (
                <FormItem>
                  <FormLabel>{t('auth.fields.password')}</FormLabel>
                  <FormControl>
                    <PasswordInput autoComplete="new-password" {...field} onBlur={blurIfFilled(field)} />
                  </FormControl>
                  <PasswordStrength password={field.value} />
                  <FormMessage />
                </FormItem>
              )}
            />
            <FormField
              control={form.control}
              name="confirmation"
              render={({ field }) => (
                <FormItem>
                  <FormLabel>{t('auth.fields.confirmation')}</FormLabel>
                  <FormControl>
                    <PasswordInput autoComplete="new-password" {...field} onBlur={blurIfFilled(field)} />
                  </FormControl>
                  <FormMessage />
                </FormItem>
              )}
            />
            <p className="text-xs text-muted-foreground sm:col-span-2">{t('auth.password.rule')}</p>
            <FormField
              control={form.control}
              name="acceptTerms"
              render={({ field }) => (
                <FormItem className="sm:col-span-2">
                  <div className="flex items-center gap-2">
                    <FormControl>
                      <Checkbox checked={field.value} onCheckedChange={(checked) => field.onChange(checked === true)} />
                    </FormControl>
                    <FormLabel className="cursor-pointer text-sm font-normal">{t('auth.signup.acceptTerms')}</FormLabel>
                  </div>
                  <FormMessage />
                </FormItem>
              )}
            />
          </div>
        )}

        <div className="flex items-center justify-between gap-3">
          {step > 1 ? (
            <Button type="button" variant="outline" onClick={() => setStep(step - 1)} disabled={busy}>
              {t('common.back')}
            </Button>
          ) : (
            <span />
          )}
          {step < STEPS.length ? (
            <Button type="button" onClick={next}>
              {t('common.next')}
            </Button>
          ) : (
            <Button type="submit" disabled={busy}>
              {busy && <LoaderCircle className="size-4 animate-spin" />}
              {t('auth.signup.submit')}
            </Button>
          )}
        </div>

        <div className="text-center text-sm text-muted-foreground">
          {t('auth.signup.hasAccount')}{' '}
          <Link to="/auth/signin" className="text-sm font-semibold text-foreground hover:text-primary">
            {t('auth.signup.signin')}
          </Link>
        </div>
      </form>
    </Form>
  );
}
