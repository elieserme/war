/**
 * A report printed from the page it is about (the closing of a cash session, the sheet of an
 * inventory count): the PDF of the API opened in a new tab. Hidden when the catalog of the user
 * does not have the report.
 */
import { useState } from 'react';
import { LoaderCircle, Printer } from '@/components/icons';
import { toast } from 'sonner';
import { errorMessage } from '@/api/client';
import { emitFile, useReportCatalog } from '@/api/reports';
import { Button } from '@/components/ui/button';

export function ReportButton({ report, values, label = 'Imprimir' }: { report: string; values: Record<string, string>; label?: string }) {
  const catalog = useReportCatalog();
  const [busy, setBusy] = useState(false);
  if (!catalog.data?.some((each) => each.id === report)) return null;
  return (
    <Button
      variant="outline"
      disabled={busy}
      onClick={async () => {
        setBusy(true);
        try {
          await emitFile(report, values, 'pdf', true);
        } catch (error) {
          toast.error(errorMessage(error));
        } finally {
          setBusy(false);
        }
      }}
    >
      {busy ? <LoaderCircle className="animate-spin" /> : <Printer />} {label}
    </Button>
  );
}
