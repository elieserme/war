import { readFileSync } from 'node:fs';
import { expect, test } from 'vitest';
import { iconWeightsOf, keepWeights } from '../../vite-icon-weights';

// Read from the root of the frontend, where vitest runs
const icons = iconWeightsOf(readFileSync('src/components/icons.tsx', 'utf8'));
const defs = (name: string) => readFileSync(`node_modules/@phosphor-icons/react/dist/defs/${name}.es.js`, 'utf8');

test('each icon of icons.tsx has its weight, and the others it declares', () => {
  expect(icons.size).toBeGreaterThan(100);
  expect([...icons.get('Plus')!]).toEqual(['bold']);
  expect([...icons.get('Circle')!]).toEqual(['fill']);
  expect([...icons.get('Star')!].sort()).toEqual(['duotone', 'fill']);
  expect([...icons.get('Sun')!].sort()).toEqual(['duotone', 'regular']);
});

test('the build leaves in every icon only the weights it has (the layout of the package is the one known)', () => {
  for (const [name, kept] of icons) {
    const code = keepWeights(defs(name), kept);
    expect(code, name).not.toBeNull();
    const left = [...code!.matchAll(/^    "(\w+)",$/gm)].map((match) => match[1]).sort();
    expect(left, name).toEqual([...kept].sort());
  }
});
