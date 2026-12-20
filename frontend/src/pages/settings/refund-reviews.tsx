import { api, ApiError, errorMessage } from '@/api/client';
import { reportDateTime } from '@/api/report-calendar';
import { formatMoney } from '@/shared/format';
import { useQuery } from '@tanstack/react-query';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { FormAlert } from '@/components/erp/form-alert';

type Review = {
  invoiceId: string;
  reviewReference: string;
  pendingRefundAmount: string;
  lastReceivedAt: string;
};

export function RefundReviews({ scope }: { scope: string }) {
  const reviews = useQuery({
    queryKey: ['refund-reviews', scope],
    queryFn: ({ signal }) =>
      api.get<Review[]>('/billing/refund-reviews', {}, { signal }),
    retry: false,
    gcTime: 0,
  });
  if (
    reviews.error instanceof ApiError &&
    [403, 404].includes(reviews.error.status)
  )
    return null;
  if (reviews.isError)
    return <FormAlert message={errorMessage(reviews.error)} />;
  if (!reviews.data?.length) return null;
  return (
    <Card>
      <CardHeader className="flex items-center justify-between gap-2">
        <CardTitle>Reembolsos em revisão</CardTitle>
        <Button
          variant="outline"
          disabled={reviews.isFetching}
          onClick={() => void reviews.refetch()}
        >
          Atualizar pendências
        </Button>
      </CardHeader>
      <CardContent className="space-y-3 text-sm">
        <p>
          A plataforma confere os avisos sem pagamento correspondente. As vagas
          permanecem inalteradas durante a revisão.
        </p>
        {reviews.data.map((item) => (
          <div className="border-t pt-3 break-words" key={item.invoiceId}>
            <p>
              <strong>{formatMoney(item.pendingRefundAmount)}</strong> · Fatura{' '}
              {item.invoiceId}
            </p>
            <p className="text-muted-foreground">
              Último aviso em {reportDateTime(item.lastReceivedAt)} (São Paulo)
            </p>
            <p>Referência para revisão</p>
            <code className="select-all break-all">{item.reviewReference}</code>
          </div>
        ))}
      </CardContent>
    </Card>
  );
}
