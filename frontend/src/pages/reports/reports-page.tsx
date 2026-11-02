/**
 * Relatórios (06 §5): the catalog of GET /reports (only what the user can emit), by section.
 */
import { BarChart3, ChevronRight, FileText } from 'lucide-react';
import { Link } from 'react-router-dom';
import { REPORT_SECTIONS, sectionOf, useReportCatalog } from '@/api/reports';
import { errorMessage } from '@/api/client';
import { Card, CardContent } from '@/components/ui/card';
import { Skeleton } from '@/components/ui/skeleton';
import { FormAlert } from '@/components/erp/form-alert';
import { PageToolbar } from '@/layouts/demo6/components/toolbar';

export function ReportsPage() {
  const catalog = useReportCatalog();
  const reports = catalog.data ?? [];
  const sections = [...REPORT_SECTIONS.map((section) => section.title), 'Outros']
    .map((title) => ({ title, reports: reports.filter((report) => sectionOf(report.id) === title) }))
    .filter((section) => section.reports.length);

  return (
    <div className="container pb-5">
      <PageToolbar />
      {catalog.isLoading && <Skeleton className="h-60" />}
      {catalog.isError && <FormAlert message={errorMessage(catalog.error)} />}
      {catalog.isSuccess && !reports.length && (
        <Card>
          <CardContent className="flex flex-col items-center gap-2 py-12 text-center text-muted-foreground">
            <BarChart3 className="size-8" />
            Nenhum relatório liberado para você.
          </CardContent>
        </Card>
      )}
      <div className="space-y-7">
        {sections.map((section) => (
          <section key={section.title}>
            <h2 className="mb-3 text-base font-semibold text-mono">{section.title}</h2>
            <div className="grid gap-4 sm:grid-cols-2 xl:grid-cols-3">
              {section.reports.map((report) => (
                <Link key={report.id} to={`/reports/${report.id}`} className="group">
                  <Card className="h-full transition-colors group-hover:border-primary">
                    <CardContent className="flex items-start gap-3.5 pt-5">
                      <span className="flex size-9 shrink-0 items-center justify-center rounded-lg bg-primary/10 text-primary">
                        <FileText className="size-4.5" />
                      </span>
                      <div className="min-w-0 grow">
                        <div className="font-medium text-mono">{report.title}</div>
                        <div className="text-sm text-secondary-foreground">{report.description}</div>
                      </div>
                      <ChevronRight className="mt-1 size-4 shrink-0 text-muted-foreground transition-transform group-hover:translate-x-0.5" />
                    </CardContent>
                  </Card>
                </Link>
              ))}
            </div>
          </section>
        ))}
      </div>
    </div>
  );
}
