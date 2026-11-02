import { TrashPage } from '@/components/erp/trash-page';
import { formatDocument, Partner } from './partner-model';

const describe = (partner: Partner) => ({
  name: partner.tradeName || partner.name,
  detail: [formatDocument(partner.personType, partner.document), partner.isCustomer && 'Cliente', partner.isSupplier && 'Fornecedor'].filter(Boolean).join(' · '),
});

export function PartnerTrashPage() {
  return <TrashPage<Partner> resource="/partners" title="Lixeira de clientes e fornecedores" backTo="/registry/partners" describe={describe} />;
}
