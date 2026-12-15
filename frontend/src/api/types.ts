/**
 * Types of the API, from its OpenAPI document (openapi.ts, generated from GET /openapi/v1.json by
 * `npm run gen:api`; 02-api.md §15). The answers of the API are checked against that document by
 * its tests, so a property of an answer is never absent and is null only where the type says so.
 */
import type { components, paths } from './openapi';

/** A schema of the document: an answer (`Schema<'Color'>`) or a body (`Schema<'ColorInput'>`). */
export type Schema<Name extends keyof components['schemas']> = components['schemas'][Name];

/** The JSON answered by a route with 200 (`Answer<'/v1/enums', 'get'>`). */
export type Answer<Path extends keyof paths, Method extends keyof paths[Path]> = paths[Path][Method] extends {
  responses: { 200: { content: { 'application/json': infer T } } };
}
  ? T
  : never;

export type UserView = Schema<'UserView'>;
export type CompanyView = Schema<'CompanyView'>;
export type CompanyAccess = Schema<'CompanyAccess'>;
export type AuthResponse = Schema<'AuthResponse'>;
export type MeResponse = Schema<'MeResponse'>;
export type InvitationPreview = Schema<'InvitationPreview'>;
export type SignInResult = Schema<'SignInResult'>;
export type MfaChallenge = Schema<'MfaChallenge'>;
export type MfaStatus = Schema<'MfaStatus'>;
export type SocialStatus = Schema<'SocialStatus'>;
export type MfaSetup = Schema<'MfaSetup'>;
export type SessionView = Schema<'SessionView'>;
export type SignUpRequest = Schema<'SignUpRequest'>;
export type CnpjLookup = Schema<'CnpjLookup'>;
export type Store = Schema<'Store'>;
export type DashboardFigures = Schema<'DashboardFigures'>;
export type DashboardSummary = Schema<'DashboardSummary'>;

export type TaxRegime = NonNullable<NonNullable<SignUpRequest['company']>['taxRegime']>;
export type Address = NonNullable<NonNullable<SignUpRequest['company']>['address']>;

export type Enums = Answer<'/v1/enums', 'get'>;
export type EnumValue = Enums[string][number];
export type SalesChartPoint = Answer<'/v1/dashboard/sales-chart', 'get'>[number];

/**
 * An error of the API (application/problem+json, 02 §8.2), as client.ts reads it: `code` is what to
 * decide on, `errors` the messages of a 422 by field.
 */
export type Problem = Partial<Schema<'Problem'>> & { status: number };

/** Money and quantities travel as decimal strings ("12.50"). */
export type Decimal = string;

export type DashboardPeriod = 'today' | '7d' | '30d' | 'month' | 'custom';

/** A page of a list (02 §8.1): rows and the total of X-Total-Count. */
export interface Page<T> {
  rows: T[];
  total: number;
}
