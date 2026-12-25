"""Check the API's SQL entry points and the interceptors emitted by the Release build."""
from pathlib import Path
import re
import sys

API = Path(__file__).resolve().parents[1] / "src/Decisao.Core.Api"
DIRECT = re.compile(r"\b(?:NpgsqlCommand|NpgsqlBatch(?:Command)?|ExecuteNonQuery(?:Async)?|CreateCommand|CreateBatch)\b")
QUERY = re.compile(r"\.(Query(?:First|Single|Multiple|Unbuffered)?(?:OrDefault)?(?:Async)?)\s*[<(]")
LOCATION = re.compile(r'InterceptsLocationAttribute\("([^"]+)", (\d+), (\d+)\)')


def check(generated):
    locations = set()
    for file in generated.rglob("Decisao.Core.Api.generated.cs"):
        if "DapperInterceptorGenerator" in str(file):
            for path, line, column in LOCATION.findall(file.read_text()):
                locations.add((path.split("Decisao.Core.Api/")[-1], int(line), int(column)))
    problems = []
    calls = 0
    for file in API.rglob("*.cs"):
        relative = file.relative_to(API)
        if relative.parts[0] in ("obj", "bin"):
            continue
        for number, line in enumerate(file.read_text().splitlines(), 1):
            if line.lstrip().startswith("//"):
                continue
            if DIRECT.search(line):
                problems.append(f"{relative}:{number} use Dapper.AOT for SQL commands")
            for match in QUERY.finditer(line):
                calls += 1
                if (relative.as_posix(), number, match.start(1) + 1) not in locations:
                    problems.append(f"{relative}:{number} missing Dapper.AOT interceptor")
    if not calls or not locations:
        problems.append("Build with -p:EmitCompilerGeneratedFiles=true before checking interceptors")
    if problems:
        raise SystemExit("\n".join(problems))
    print(f"Verified {calls} intercepted queries and checked API source for direct commands")


if __name__ == "__main__":
    check(Path(sys.argv[1]) if len(sys.argv) > 1 else API / "obj/Release/net11.0/generated")
