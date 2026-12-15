#!/usr/bin/env python3
"""Extrai do documento OpenAPI da ACBr API (dev.acbr.api.br/docs) só as operações que o dfe
serve, com os schemas e requestBodies que elas usam, para docs/acbr.json.

    scripts/build.sh && python3 scripts/openapi-acbr.py acbr-openapi.json   (na pasta dfe)

As rotas servidas vêm do próprio binário ("dfe routes"; DFE_BIN para outro). O dfe junta docs/acbr.json com
docs/dfe.json (escrito à mão) ao subir e serve o resultado em /openapi/v1.json.
"""
import json, os, re, subprocess, sys

src = json.load(open(sys.argv[1], encoding='utf-8'))
out = subprocess.run([os.environ.get('DFE_BIN', 'build/dfe'), 'routes'], check=True, capture_output=True, text=True).stdout
served = {(m.lower(), p) for m, p in (line.split(' ', 1) for line in out.splitlines() if line.strip())}

paths = {}
for path, item in src['paths'].items():
    ops = {k: v for k, v in item.items() if (k, path) in served}
    if ops:
        if 'parameters' in item:
            ops['parameters'] = item['parameters']
        paths[path] = ops

# o bloco de consumo (cobrança da ACBr API) não vale para o dfe
CONSUMO = re.compile(r'(\r?\n)*\*\*Informações adicionais\*\*:(\r?\n)+- Consumo:[^\n]*$')
for item in paths.values():
    for op in item.values():
        if isinstance(op, dict) and 'description' in op:
            op['description'] = CONSUMO.sub('', op['description']).rstrip()

# componentes referenciados, transitivamente
need = {}
def walk(node):
    if isinstance(node, dict):
        ref = node.get('$ref')
        if isinstance(ref, str) and ref.startswith('#/components/'):
            _, _, kind, name = ref.split('/', 3)
            if name not in need.setdefault(kind, set()):
                need[kind].add(name)
                walk(src['components'][kind][name])
        for v in node.values():
            walk(v)
    elif isinstance(node, list):
        for v in node:
            walk(v)
walk(paths)

used_tags = {t for item in paths.values() for op in item.values() if isinstance(op, dict) for t in op.get('tags', [])}
out = {
    'x-origem': 'ACBr API %s (dev.acbr.api.br/docs): só as operações que o dfe serve' % src['info'].get('version', ''),
    'tags': [t for t in src.get('tags', []) if t['name'] in used_tags],
    'paths': paths,
    'components': {kind: {n: src['components'][kind][n] for n in sorted(names)} for kind, names in sorted(need.items())},
}
json.dump(out, open('docs/acbr.json', 'w', encoding='utf-8'), ensure_ascii=False, indent=1, sort_keys=False)
n = sum(1 for item in paths.values() for k in item if k != 'parameters')
print('docs/acbr.json: %d operações, %s' % (n, ', '.join('%d %s' % (len(v), k) for k, v in sorted(need.items()))))
