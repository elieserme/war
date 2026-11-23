package fiscal

import (
	"context"
	"fmt"
	"time"

	"decisao/internal/core"
)

// The notas a month of the plan (11 §11.3): what goes to the ACBr API in the name of the company
// and spends its credit. The NF-e and NFS-e created in the calendar month of São Paulo, in any
// status (a rejected one is spent too), and the events (CC-e and inutilizações, F11.8). The NFS-e
// of the subscription (platform_fiscal_document) is of the platform and does not count.

// MonthDocuments are the notas of the company in the month of now
func MonthDocuments(ctx context.Context, q core.Querier, tenant string, now time.Time) (int64, error) {
	var n int64
	err := q.QueryRow(ctx, `with month as (select date_trunc('month', $2::timestamptz at time zone 'America/Sao_Paulo')
		at time zone 'America/Sao_Paulo' as start)
		select (select count(*) from fiscal_document, month where tenant_id = $1 and created_at >= month.start)
		+ (select count(*) from fiscal_event, month where tenant_id = $1 and created_at >= month.start)`,
		tenant, now).Scan(&n)
	return n, core.DBErr(err)
}

// checkPlan is 409 plan_limit when the notas of the month reached the limit of the plan. It runs
// in the transaction that creates the nota, with the subscription locked, so two notas at once
// are counted one after the other. A company without a subscription has no limit.
func checkPlan(ctx context.Context, tx *core.Tx, tenant string) error {
	var name string
	var limit *int32
	err := tx.QueryRow(ctx, `select p.name, p.max_fiscal_documents from public.subscription s
		join public.plan p on p.id = s.plan_id where s.company_id = $1 for update of s`, tenant).Scan(&name, &limit)
	if core.IsNoRows(err) || (err == nil && limit == nil) {
		return nil
	}
	if err != nil {
		return core.DBErr(err)
	}
	n, err := MonthDocuments(ctx, tx, tenant, tx.Now)
	if err != nil {
		return err
	}
	if n >= int64(*limit) {
		notas := "1 nota"
		if *limit != 1 {
			notas = fmt.Sprintf("%d notas", *limit)
		}
		return core.Conflict("plan_limit", fmt.Sprintf("O plano %s permite %s por mês. Troque de plano em Configurações > Assinatura.", name, notas))
	}
	return nil
}
