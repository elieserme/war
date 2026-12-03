import { describe, expect, it } from 'vitest';
import { groupFields } from '@/api/contracts';
import { BLANK, boldAt, contractBlocks, contractFieldKeys, contractRuns, fillContract, insertAt, titleAt, unknownFields } from './contracts';

describe('the text of a contract', () => {
  it('is titles and paragraphs', () => {
    expect(contractBlocks('# Contrato\nPrimeira linha\nsegunda\n\n\n**1.** Objeto\n#sem espaço')).toEqual([
      { kind: 'title', text: 'Contrato' },
      { kind: 'paragraph', text: 'Primeira linha\nsegunda' },
      { kind: 'paragraph', text: '**1.** Objeto\n#sem espaço' },
    ]);
    expect(contractBlocks('\r\n  \r\nTexto\r\n')).toEqual([{ kind: 'paragraph', text: 'Texto' }]);
    expect(contractBlocks('')).toEqual([]);
  });

  it('marks the bold runs, leaving an unclosed ** as typed', () => {
    expect(contractRuns('De **Maria** e **João**.')).toEqual([
      { text: 'De ', bold: false },
      { text: 'Maria', bold: true },
      { text: ' e ', bold: false },
      { text: 'João', bold: true },
      { text: '.', bold: false },
    ]);
    expect(contractRuns('sem **fim')).toEqual([{ text: 'sem **fim', bold: false }]);
  });

  it('fills the fields, a blank line for one without a value', () => {
    const body = 'Eu, {{cliente.nome}}, CPF {{ Cliente.Documento }}, em {{data}}.';
    expect(contractFieldKeys(body)).toEqual(['cliente.nome', 'cliente.documento', 'data']);
    expect(fillContract(body, { 'cliente.nome': 'Maria', 'cliente.documento': ' ', data: '03/12/2026' })).toBe(`Eu, Maria, CPF ${BLANK}, em 03/12/2026.`);
  });

  it('finds the fields its kind does not have', () => {
    expect(unknownFields('{{cliente.nome}} {{os.numero}} {{venda.total}} {{venda.total}}', ['cliente.nome', 'os.numero'])).toEqual(['{{venda.total}}']);
  });
});

describe('the editor', () => {
  it('puts a field at the cursor, over the selection', () => {
    expect(insertAt('Olá , tudo bem?', 4, 4, '{{cliente.nome}}')).toEqual({ text: 'Olá {{cliente.nome}}, tudo bem?', start: 20, end: 20 });
    expect(insertAt('Olá NOME!', 4, 8, '{{cliente.nome}}')).toEqual({ text: 'Olá {{cliente.nome}}!', start: 20, end: 20 });
  });

  it('makes the selection bold', () => {
    expect(boldAt('um dois três', 3, 7)).toEqual({ text: 'um **dois** três', start: 5, end: 9 });
    expect(boldAt('ab', 1, 1)).toEqual({ text: 'a**texto**b', start: 3, end: 8 });
  });

  it('makes the line of the cursor a title, and back', () => {
    const titled = titleAt('primeira\nsegunda linha', 12);
    expect(titled).toEqual({ text: 'primeira\n# segunda linha', start: 14, end: 14 });
    expect(titleAt(titled.text, titled.start)).toEqual({ text: 'primeira\nsegunda linha', start: 12, end: 12 });
    expect(titleAt('linha', 0).text).toBe('# linha');
  });

  it('groups the fields by what they are about', () => {
    const field = (key: string) => ({ key, label: key, example: '' });
    const groups = groupFields(['cliente.nome', 'data', 'os.numero', 'empresa.nome', 'cliente.email'].map(field));
    expect(groups.map((group) => [group.label, group.fields.map((item) => item.key)])).toEqual([
      ['Cliente', ['cliente.nome', 'cliente.email']],
      ['Ordem de serviço', ['os.numero']],
      ['Empresa', ['empresa.nome']],
      ['Outros', ['data']],
    ]);
  });
});
