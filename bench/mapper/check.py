"""Validate generated interceptors, count hand-written code and measure native binaries."""
import json
from pathlib import Path
import sys


def lines(source):
    return sum(bool(line.strip()) for line in source.splitlines())


root = Path(sys.argv[1])
for mode in ("direct", "mapper"):
    api = root / mode / "src/Decisao.Core.Api"
    generated, = (api / "obj/Release/net11.0/linux-x64/generated").glob("**/Dapper.CodeAnalysis.DapperInterceptorGenerator/*.cs")
    source = generated.read_text()
    sites = [line for line in source.splitlines() if "CompilerServices.InterceptsLocationAttribute(" in line]
    reads = sum("/Reads.cs" in line for line in sites)
    sales = sum("/SaleLookups.cs" in line for line in sites)
    assert (reads, sales) == ((4, 2) if mode == "mapper" else (0, 0)), sites
    assert sum("/UsersEndpoints.cs" in line for line in sites) == 1
    cancellation_bindings = source.count("return args.CancellationToken;")
    if mode == "direct":
        baseline_bindings = cancellation_bindings
    else:
        assert cancellation_bindings == baseline_bindings + 3
    branches = (api / "Reads.cs").read_text().rsplit("#if MAPPER", 1)[1].split("#endif")[0].split("#else")
    binary = root / ("out-" + mode) / "Decisao.Core.Api"
    print(json.dumps(dict(mode=mode, binary_bytes=binary.stat().st_size, read_interceptors=reads,
                          sale_interceptors=sales, read_lines=lines(branches[0 if mode == "mapper" else 1]),
                          sale_file_lines=lines((api / "Features/Sales/SaleLookups.cs").read_text()),
                          generated_lines=lines(source))))
