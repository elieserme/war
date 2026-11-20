/** The errors of a request: an answer of the API (problem+json, 02 §8.2) or no connection. */
import type {Problem} from './types';

/** Messages of the answers without a body (02 §8.2: a 409 of the database has none). */
const STATUS_MESSAGES: Record<number, string> = {
  403: 'Você não tem permissão para esta ação.',
  404: 'Registro não encontrado.',
  409: 'Já existe um registro com estes dados, ou ele está em uso por outro registro.',
  413: 'O arquivo é grande demais.',
  429: 'Muitas tentativas. Aguarde um pouco e tente de novo.',
};

export class ApiError extends Error {
  readonly status: number;
  readonly problem: Problem;

  constructor(status: number, problem: Problem) {
    super(
      problemMessage(problem) ??
        STATUS_MESSAGES[status] ??
        (status >= 500 ? 'Erro no servidor. Tente novamente em instantes.' : `HTTP ${status}`),
    );
    this.name = 'ApiError';
    this.status = status;
    this.problem = problem;
  }

  get code(): string | undefined {
    return this.problem.code;
  }
}

/** The message to show for a problem: the first field error, else the detail or title. */
export function problemMessage(problem: Problem | null | undefined): string | null {
  if (!problem) return null;
  const first = problem.errors ? Object.values(problem.errors).flat()[0] : undefined;
  return first ?? problem.detail ?? problem.title ?? null;
}

/** Thrown when the API cannot be reached (no connection, DNS, timeout). */
export class NetworkError extends Error {
  constructor() {
    super('Sem conexão com o servidor. Verifique a internet e tente novamente.');
    this.name = 'NetworkError';
  }
}

/** Message for any error thrown by a request (ApiError, network, other). */
export function errorMessage(error: unknown, fallback = 'Não foi possível concluir. Tente novamente.'): string {
  if (error instanceof ApiError || error instanceof NetworkError) return error.message;
  return fallback;
}
