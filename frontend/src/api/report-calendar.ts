const timeZone = 'America/Sao_Paulo';
const calendar = new Intl.DateTimeFormat('sv-SE', {
  timeZone,
  year: 'numeric',
  month: '2-digit',
  day: '2-digit',
});

export function reportToday(now = new Date()) {
  return calendar.format(now);
}

export function reportDateTime(value: unknown) {
  if (value == null || value === '') return '—';
  return new Date(String(value)).toLocaleString('pt-BR', {
    timeZone,
    dateStyle: 'short',
    timeStyle: 'short',
  });
}

export const reportPeriods = {
  today: 'Hoje',
  yesterday: 'Ontem',
  week: 'Últimos 7 dias',
  month: 'Mês até hoje',
  previous: 'Mês anterior',
  year: 'Ano até hoje',
};

// Do calendar arithmetic on the resolved date, independently of the browser's offset.
export function resolvePeriod(
  period: keyof typeof reportPeriods,
  now = new Date(),
) {
  const dateTo = reportToday(now);
  const day = new Date(dateTo + 'T00:00:00Z');
  const iso = () => day.toISOString().slice(0, 10);
  switch (period) {
    case 'today':
      return { dateFrom: dateTo, dateTo };
    case 'yesterday':
      day.setUTCDate(day.getUTCDate() - 1);
      return { dateFrom: iso(), dateTo: iso() };
    case 'week':
      day.setUTCDate(day.getUTCDate() - 6);
      return { dateFrom: iso(), dateTo };
    case 'month':
      return { dateFrom: dateTo.slice(0, 8) + '01', dateTo };
    case 'previous':
      day.setUTCDate(0);
      return { dateFrom: iso().slice(0, 8) + '01', dateTo: iso() };
    case 'year':
      return { dateFrom: dateTo.slice(0, 4) + '-01-01', dateTo };
  }
}
