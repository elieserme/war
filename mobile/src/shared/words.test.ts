import {amountInWords} from './words';

test('amounts in words, as the API writes them', () => {
  const cases: [number, string][] = [
    [18035, 'cento e oitenta reais e trinta e cinco centavos'],
    [100, 'um real'],
    [1, 'um centavo'],
    [0, 'zero reais'],
    [100_000_000, 'um milhão de reais'],
    [100_010_000, 'um milhão e cem reais'],
    [234567, 'dois mil, trezentos e quarenta e cinco reais e sessenta e sete centavos'],
    [120000, 'mil e duzentos reais'],
  ];
  for (const [cents, words] of cases) expect(amountInWords(cents)).toBe(words);
});
