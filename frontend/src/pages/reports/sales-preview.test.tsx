import { api } from '@/api/client';
import * as reports from '@/api/reports';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createRoot } from 'react-dom/client';
import { expect, it, vi } from 'vitest';
import { SalesBuilder } from './sales-builder';

vi.mock('@/auth/auth-context', () => ({
  useAuth: () => ({ company: { id: 'shop' }, user: { id: 'reader' } }),
}));
vi.mock('@/layouts/app/components/page-header', () => ({
  PageToolbar: () => null,
}));

const report: reports.ReportEntry = {
  id: 'sales-item-totals',
  title: 'Resumo de vendas',
  description: '',
  orientation: 'portrait',
  permission: 'reports.sales',
  formats: ['csv', 'xlsx', 'pdf', 'json'],
  columns: [
    { key: 'netSales', label: 'Vendas líquidas', type: 'money', sum: false },
    {
      key: 'grossMargin',
      label: 'Margem bruta',
      type: 'percent',
      sum: false,
    },
  ],
  params: ['dateFrom', 'dateTo'].map((name) => ({
    name,
    label: name,
    type: 'date',
    required: true,
    defaultValue: '2026-12-19',
    values: null,
  })),
};
it('renders weighted margin and exports the reordered subset shown on screen', async () => {
  const client = new QueryClient();
  const host = document.createElement('div');
  const root = createRoot(host);
  const request = vi
    .spyOn(api, 'get')
    .mockResolvedValue({ netSales: '400.00', grossMargin: '17.5000' });
  const download = vi.spyOn(reports, 'emitFile').mockResolvedValue(undefined);
  try {
    root.render(
      <QueryClientProvider client={client}>
        <SalesBuilder report={report} Filter={() => null} />
      </QueryClientProvider>,
    );
    await vi.waitFor(() => expect(host.textContent).toContain('17,50%'));
    expect(host.textContent).toContain('400,00');
    host
      .querySelector<HTMLButtonElement>('[aria-label="Subir Margem bruta"]')!
      .click();
    await vi.waitFor(() =>
      expect(host.querySelector('strong')?.textContent).toBe('17,50%'),
    );
    expect(request).toHaveBeenLastCalledWith(
      '/reports/sales-item-totals',
      expect.objectContaining({ columns: 'grossMargin,netSales' }),
      expect.anything(),
    );
    host.querySelector<HTMLInputElement>('input')!.click();
    await vi.waitFor(() =>
      expect(host.querySelectorAll('strong')).toHaveLength(1),
    );
    await vi.waitFor(() =>
      expect(host.querySelector('strong')?.textContent).toBe('17,50%'),
    );
    expect(host.textContent).not.toContain('400,00');
    Array.from(host.querySelectorAll('button'))
      .find((button) => button.textContent === 'Excel')!
      .click();
    await vi.waitFor(() =>
      expect(download).toHaveBeenCalledWith(
        report.id,
        {
          dateFrom: '2026-12-19',
          dateTo: '2026-12-19',
          columns: 'grossMargin',
        },
        'xlsx',
      ),
    );
  } finally {
    root.unmount();
    client.clear();
    vi.restoreAllMocks();
  }
});

it('keeps preview dates for downloads across São Paulo midnight', async () => {
  const client = new QueryClient();
  const host = document.createElement('div');
  const root = createRoot(host);
  const request = vi
    .spyOn(api, 'get')
    .mockResolvedValue({ netSales: '100.00', grossMargin: '40.0000' });
  const download = vi.spyOn(reports, 'emitFile').mockResolvedValue(undefined);
  try {
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date('2027-01-01T02:59:59Z'));
    root.render(
      <QueryClientProvider client={client}>
        <SalesBuilder report={report} Filter={() => null} />
      </QueryClientProvider>,
    );
    await vi.waitFor(() => expect(host.textContent).toContain('100,00'));
    const click = (label: string) =>
      Array.from(host.querySelectorAll('button'))
        .find((button) => button.textContent === label)!
        .click();
    click('Hoje');
    const selection = {
      dateFrom: '2026-12-31',
      dateTo: '2026-12-31',
      columns: 'netSales,grossMargin',
    };
    await vi.waitFor(() => {
      expect(request).toHaveBeenLastCalledWith(
        '/reports/sales-item-totals',
        { ...selection, format: 'json' },
        expect.anything(),
      );
      expect(host.textContent).toContain('100,00');
    });
    vi.setSystemTime(new Date('2027-01-01T03:00:01Z'));
    click('CSV');
    await vi.waitFor(() =>
      expect(download).toHaveBeenCalledWith(report.id, selection, 'csv'),
    );
  } finally {
    vi.useRealTimers();
    root.unmount();
    client.clear();
    vi.restoreAllMocks();
  }
});

it('renders server monthly subtotals and the weighted grand total', async () => {
  const client = new QueryClient();
  const host = document.createElement('div');
  const root = createRoot(host);
  const request = vi.spyOn(api, 'get').mockResolvedValue({
    groups: [
      {
        period: '2024-01',
        values: { netSales: '100.00', grossMargin: '40.0000' },
      },
      {
        period: '2024-02',
        values: { netSales: '300.00', grossMargin: '10.0000' },
      },
    ],
    totals: { netSales: '400.00', grossMargin: '17.5000' },
  });
  const grouped: reports.ReportEntry = {
    ...report,
    params: [
      ...report.params,
      {
        name: 'groupBy',
        type: 'enum',
        label: 'Agrupar por',
        required: true,
        values: ['month'],
        defaultValue: 'month',
      },
    ],
  };
  try {
    root.render(
      <QueryClientProvider client={client}>
        <SalesBuilder report={grouped} Filter={() => null} />
      </QueryClientProvider>,
    );
    await vi.waitFor(() =>
      expect(host.querySelector('tfoot')?.textContent).toContain('17,50%'),
    );
    expect(host.querySelector('tbody')?.textContent).toContain('01/2024');
    expect(host.querySelector('tbody')?.textContent).toContain('40,00%');
    expect(host.querySelector('tfoot')?.textContent).toContain('400,00');
    expect(request).toHaveBeenCalledWith(
      '/reports/sales-item-totals',
      expect.objectContaining({ groupBy: 'month' }),
      expect.anything(),
    );
  } finally {
    root.unmount();
    client.clear();
    vi.restoreAllMocks();
  }
});
