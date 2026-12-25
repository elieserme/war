"""Extend the standard load client and harness in a disposable directory."""
from pathlib import Path
import shutil
import sys

work = Path(sys.argv[1]).resolve()
shutil.copytree('bench/load2', work / 'client')
path = work / 'client/main.go'
scenarios = ''
for name in ['static', 'jwt', 'access', 'raw', 'mapped', 'full', 'fresh', 'uncached']:
    suffix = '/" + ids["product"]' if name in ('raw', 'mapped', 'full', 'uncached') else '"'
    scenarios += f'    "{name}": func(ids map[string]string) (string,string,[]byte) {{ return "GET","/bench/{name}{suffix},nil }},\n'
path.write_text(path.read_text().replace('    "health":'.strip(), scenarios + '"health":'))
code = Path('bench/go-core/run.sh').read_text()
code = code.replace('cd "$(dirname "$0")/../.."', '# Run from repository root.')
code = code.replace('bench/go-core/measure.py', 'bench/decision/measure.py')
code = code.replace('phases=(reads writes)', 'phases=(writes reads)')
(work / 'run.sh').write_text(code)
(work / 'base.sh').write_text(code.replace('phases=(writes reads)', 'phases=(reads)').replace(
    'bench/decision/measure.py', 'bench/decision/contracts.py'))
