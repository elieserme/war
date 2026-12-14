/**
 * Each Phosphor icon carries its six weights (thin, light, regular, bold, fill, duotone), and the
 * app draws one: src/components/icons.tsx gives every icon its weight (and names the others a
 * screen may ask for). This plugin reads that file and, in the build, leaves in each icon only
 * the weights it names; the rest was five sixths of the icons, all in the first chunk.
 *
 * Only in the build (in dev Vite serves the package pre-bundled). The types of icons.tsx are
 * what keeps a screen from asking for a weight that is not there.
 */
import { readFileSync } from 'node:fs';
import type { Plugin } from 'vite';

const ALL = ['thin', 'light', 'regular', 'bold', 'fill', 'duotone'];

/** The weights of each icon, by its name in the package: "Plus" → bold */
export function iconWeightsOf(source: string): Map<string, Set<string>> {
  const weights = new Map<string, Set<string>>();
  for (const [, helper, name, rest] of source.matchAll(/\b(bold|duotone|preset)\(P\.(\w+?)Icon\b([^)]*)\)/g)) {
    const set = weights.get(name) ?? new Set<string>();
    if (helper !== 'preset') set.add(helper);
    for (const [, weight] of rest.matchAll(/'(\w+)'/g)) set.add(weight);
    weights.set(name, set);
  }
  return weights;
}

/** The module of the weights of an icon (dist/defs/<Name>.es.js) with only the ones kept */
export function keepWeights(code: string, kept: Set<string>): string | null {
  const entry = /  \[\r?\n    "(\w+)",\r?\n[\s\S]*?\r?\n  \],?\r?\n/g;
  const found = [...code.matchAll(entry)].map((match) => match[1]);
  // Another layout (a new version of the package): left as it is, whole
  if (found.length !== ALL.length || !ALL.every((weight) => found.includes(weight))) return null;
  if (![...kept].every((weight) => ALL.includes(weight))) return null;
  return code.replace(entry, (text, weight: string) => (kept.has(weight) ? text : ''));
}

export function iconWeights(iconsFile: string): Plugin {
  let weights = new Map<string, Set<string>>();
  return {
    name: 'icon-weights',
    apply: 'build',
    buildStart() {
      weights = iconWeightsOf(readFileSync(iconsFile, 'utf8'));
      if (weights.size === 0) this.warn(`no icon found in ${iconsFile}: the icons keep every weight`);
    },
    transform(code, id) {
      const name = /@phosphor-icons[\\/]react[\\/]dist[\\/]defs[\\/](\w+)\.es\.js$/.exec(id.split('?')[0])?.[1];
      const kept = name && weights.get(name);
      if (!kept) return null;
      const result = keepWeights(code, kept);
      if (result === null) {
        this.warn(`${name}: the weights of the icon were not recognized, it keeps all of them`);
        return null;
      }
      return { code: result, map: null };
    },
  };
}
