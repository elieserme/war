"""Create isolated instrumented copies. Never publish the generated applications."""
from pathlib import Path
import shutil
import sys

here = Path(__file__).resolve().parent
root = here.parents[1]
work = Path(sys.argv[1]).resolve()


def clone(source, name):
    path = work / name
    shutil.copytree(root / source, path, ignore=shutil.ignore_patterns('bin', 'obj', '.env*', '*.pem', '*.pfx', '*.key'))
    return path


def mark(path, start, steps):
    code = path.read_text()
    pos = code.index(start)
    for key, insert in steps:
        pos = code.index(key, pos)
        code = code[:pos] + insert + code[pos:]
        pos += len(insert) + len(key)
    path.write_text(code)


if sys.argv[2] == 'core':
    api = clone('core', 'core') / 'src/Decisao.Core.Api'
    shutil.copy(here / 'Probe.cs', api / 'Infrastructure/Data')
    mark(api / 'Program.cs', 'app.MapGet("/openapi', [('app.MapGet("/openapi', 'Probe.Map(app);\n')])
    mark(api / 'Infrastructure/Data/Crud/WriteEndpoints.cs', 'group.MapPost("",', [
        ('var caller =', 'var clock = new Probe.Steps();\n            '),
        *((key, 'clock.Mark();\n            ') for key in [
            'var body =', 'await using var tx =', 'if (spec.ClientIds', 'await InsertRecordAsync',
            'await spec.Hooks.AfterCreateAsync', 'await tx.CommitAsync', 'spec.Hooks.AfterCommit']),
        ('var location =', 'clock.Finish(ctx);\n            ')])
elif sys.argv[2] == 'go':
    internal = clone('archive/api', 'api') / 'internal'
    shutil.copy(here / 'probe.go.txt', internal / 'server/probe.go')
    mark(internal / 'server/server.go', 'r := core.NewRouter()', [('auth.Routes(app, r)', 'probes(app, r)\n\t')])
    access = internal / 'core/access.go'
    access.write_text(access.read_text() + """
func (a *App) ProbeClaims(c fiber.Ctx) error {
    claims,code:=a.JWT.Validate(bearer(c))
    if claims==nil {return Unauthorized(code,"invalid")}
    return CheckTenant(claims.CompanyID)
}
""")
    mark(internal / 'core/resource.go', 'import (', [
        ('"bytes"', '"time"\n\t'),
        ('func (r *resource) create(c fiber.Ctx) error {', ''),
        ('ctx := c.Context()', '''last:=time.Now()
    steps:=[]string{}
    mark:=func(){
        now:=time.Now()
        steps=append(steps,fmt.Sprint(now.Sub(last).Microseconds()))
        last=now
    }
    '''),
        *((key, 'mark()\n\t') for key in ['body, err := ReadBody', 'tx, err := Begin', 'if spec.ClientIDs',
            'if err := Insert', 'if err := spec.Hooks.AfterCreate', 'if err := tx.Commit', 'spec.Hooks.AfterWrite']),
        ('return Created(c, view', 'mark()\n\tc.Set("X-Steps",strings.Join(steps,","))\n\t')])
else:
    raise ValueError('Use core or go')
