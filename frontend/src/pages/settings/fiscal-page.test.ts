import { describe, expect, it } from 'vitest';
import { nfseEnvironments } from './fiscal-page';

describe('the environments of the NFS-e', () => {
  it('leaves only produção when the city has no homologação', () => {
    expect(nfseEnvironments(['producao']).map((option) => option.value)).toEqual(['producao']);
  });
  it('offers both when the city has both or is not known yet', () => {
    expect(nfseEnvironments(['homologacao', 'producao'])).toHaveLength(2);
    expect(nfseEnvironments([])).toHaveLength(2);
  });
});
