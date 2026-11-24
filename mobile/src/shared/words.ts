/**
 * An amount in words, as the API's sales.InWords (internal/sales/print.go): "cento e oitenta
 * reais e trinta e cinco centavos". The receipt of a sale made offline needs it (13 §4.1).
 */
const UNITS = ['zero', 'um', 'dois', 'três', 'quatro', 'cinco', 'seis', 'sete', 'oito', 'nove', 'dez', 'onze', 'doze', 'treze',
  'quatorze', 'quinze', 'dezesseis', 'dezessete', 'dezoito', 'dezenove'];
const TENS = ['', '', 'vinte', 'trinta', 'quarenta', 'cinquenta', 'sessenta', 'setenta', 'oitenta', 'noventa'];
const HUNDREDS = ['', 'cento', 'duzentos', 'trezentos', 'quatrocentos', 'quinhentos', 'seiscentos', 'setecentos', 'oitocentos',
  'novecentos'];
const SCALES: [string, string][] = [['', ''], ['mil', 'mil'], ['milhão', 'milhões'], ['bilhão', 'bilhões']];

function hundredsOf(value: number): string {
  if (value === 100) return 'cem';
  const parts: string[] = [];
  if (value >= 100) parts.push(HUNDREDS[Math.floor(value / 100)]);
  const rest = value % 100;
  if (rest >= 20 && rest % 10 === 0) parts.push(TENS[rest / 10]);
  else if (rest >= 20) parts.push(`${TENS[Math.floor(rest / 10)]} e ${UNITS[rest % 10]}`);
  else if (rest > 0) parts.push(UNITS[rest]);
  return parts.join(' e ');
}

export function integerInWords(value: number): string {
  if (value === 0) return UNITS[0];
  const groups: (string | null)[] = [];
  const numbers: number[] = [];
  for (let scale = 0; value > 0; scale++) {
    const group = value % 1000;
    numbers.unshift(group);
    let text: string | null = null;
    if (group === 0) text = null;
    else if (scale === 1 && group === 1) text = 'mil';
    else text = hundredsOf(group) + (scale > 0 ? ` ${SCALES[scale][group === 1 ? 0 : 1]}` : '');
    groups.unshift(text);
    value = Math.floor(value / 1000);
  }
  let words = '';
  groups.forEach((group, i) => {
    if (group === null) return;
    if (words) {
      // "e" before the last group when it is below 100 or a round hundred
      const last = groups.slice(i + 1).every((later) => later === null);
      words += last && (numbers[i] < 100 || numbers[i] % 100 === 0) ? ' e ' : ', ';
    }
    words += group;
  });
  return words;
}

/** The amount in cents, in words */
export function amountInWords(cents: number): string {
  const reais = Math.floor(Math.round(cents) / 100);
  const centavos = Math.round(cents) % 100;
  let words = '';
  if (reais > 0 || centavos === 0) {
    words = integerInWords(reais);
    // "um milhão de reais", but "um milhão e cem reais"
    if (reais === 1) words += ' real';
    else if (reais >= 1_000_000 && reais % 1_000_000 === 0) words += ' de reais';
    else words += ' reais';
  }
  if (centavos > 0) {
    if (words) words += ' e ';
    words += `${integerInWords(centavos)} ${centavos === 1 ? 'centavo' : 'centavos'}`;
  }
  return words;
}
