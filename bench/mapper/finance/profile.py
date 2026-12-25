"""Publish a temporary Native AOT copy with settlement timings in Server-Timing."""
from pathlib import Path
import shutil
import subprocess
import sys

dest = Path(sys.argv[1]).resolve()
dest.mkdir()
for name in ('Directory.Build.props', 'global.json'):
    shutil.copy('core/' + name, dest)
shutil.copytree('core/src', dest / 'src', ignore=shutil.ignore_patterns('bin', 'obj', '.env*', '*.pem', '*.pfx'))
api = dest / 'src/Decisao.Core.Api'
finance = api / 'Features/Finance'
revision_patch = Path(__file__).resolve().parents[2] / 'audit/revision/previous.patch'
subprocess.run(['patch', '--batch', '--fuzz=0', '-p0', '-i', str(revision_patch)], cwd=dest, check=True)
if sys.argv[2] == 'before':
    for file in finance.glob('*.cs'):
        file.write_bytes(subprocess.check_output(['git', 'show',
            'afdb8ea1:core/src/Decisao.Core.Api/Features/Finance/' + file.name]))
elif sys.argv[2] == 'after':
    # Reproduce the measured hybrid version before the audit optimization.
    subprocess.run(['patch', '--batch', '--fuzz=0', '-p0', '-i', str(Path(__file__).resolve().with_name('before-audit.patch'))],
                   cwd=dest, check=True)
else:
    raise ValueError('Expected before or after')

(api / 'SettlementTimer.cs').write_text('''using System.Diagnostics;
using System.Globalization;

internal sealed class SettlementTimer(HttpResponse response)
{
    private static readonly AsyncLocal<SettlementTimer?> Current = new();
    private readonly List<(string Name, long End)> _steps = new(24);
    private readonly long _start = Stopwatch.GetTimestamp();

    public static void Start(HttpResponse response) => Current.Value = new(response);
    public static void Mark(string name) => Current.Value?._steps.Add((name, Stopwatch.GetTimestamp()));

    public static void Finish()
    {
        if (Current.Value is not { } timer) return;
        Mark("commit");
        timer.Write();
        Current.Value = null;
    }

    private void Write()
    {
        var previous = _start;
        var values = new List<string>(_steps.Count);
        foreach (var (name, end) in _steps)
        {
            var elapsed = Stopwatch.GetElapsedTime(previous, end).TotalMilliseconds;
            values.Add(name + ";dur=" + elapsed.ToString("F4", CultureInfo.InvariantCulture));
            previous = end;
        }
        response.Headers["Server-Timing"] = string.Join(", ", values);
    }
}
''')


def instrument(file, markers):
    lines = file.read_text().splitlines()
    for anchor, stage in markers.items():
        pos, = [i for i, line in enumerate(lines) if line.strip().startswith(anchor) and (anchor != 'if (id.HasValue)' or 'return await operation.CommitAsync' in lines[i+1])]
        line = lines[pos]
        statement = {'start': 'Start(ctx.Response)', 'end': 'Finish()'}.get(stage, f'Mark("{stage}")')
        lines.insert(pos, line[:len(line)-len(line.lstrip())] + 'SettlementTimer.' + statement + ';')
    file.write_text('\n'.join(lines) + '\n')


instrument(finance / 'Settlements.cs', {
    'var caller = await AuthHelpers.': 'start',
    'var body = await AuthParitySupport.': 'auth',
    'await using var tx = await db.BeginWriteAsync': 'input',
    'var operation = FinancialOperation.From': 'begin',
    'var itemsList = new': 'replay',
    'await SettleInstallmentInTxAsync(': 'items',
    'var map = new Dictionary': 'titleAudit',
    'if (id.HasValue)': 'response',
})
instrument(finance / 'SettlementPosting.cs', {
    'if (!touchedTitles.ContainsKey': 'installmentLock',
    'if (before is not null)': 'titleBefore',
    'await FinanceLedgerService.PostTransactionAsync': 'validation',
    'var nextPaid =': 'ledger',
    'await RefreshTitleStatusAsync': 'installmentWrite',
    'return netCash;': 'titleRefresh',
    'if (after is null)': 'titleAfter',
    'if (!string.Equals(beforeJson': 'snapshots',
})
instrument(finance / 'FinanceLedgerService.cs', {
    'if (currentObj is not decimal': 'accountLock',
})
instrument(finance / 'FinancialOperation.cs', {
    'await using var read =': 'operationLock',
    'await tx.CommitAsync(ct);': 'operationSave',
})
instrument(api / 'Infrastructure/Data/DbWriteTx.cs', {
    'await Transaction.CommitAsync(ct);': 'notify',
    '_committed = true;': 'end',
})
subprocess.run(['dotnet', 'publish', 'src/Decisao.Core.Api', '-r', 'linux-x64', '-c', 'Release',
                '-p:EmitCompilerGeneratedFiles=true', '-p:NuGetAudit=false', '-o', str(dest / 'out')],
               cwd=dest, check=True)
