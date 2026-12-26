"""Check the API's SQL entry points and the interceptors emitted by the Release build."""
from pathlib import Path
import re
import sys
from xml.etree import ElementTree

API = Path(__file__).resolve().parents[1] / "src/Decisao.Core.Api"
# Dapper's positional commands also expose ExecuteReader and ExecuteScalar.
# Check how the command is created, so both typed and positional queries remain valid.
DIRECT = re.compile(
    r"\b(?:(?:Npgsql|Db)(?:Command|Batch(?:Command)?|DataAdapter)|IDbCommand"
    r"|ExecuteNonQuery(?:Async)?|Create(?:Db)?(?:Command|Batch|BatchCommand))\b"
)
QUERY = re.compile(r"\.(Query(?:First|Single|Multiple|Unbuffered)?(?:OrDefault)?(?:Async)?)\s*[<(]")
LOCATION = re.compile(r'InterceptsLocationAttribute\("([^"]+)", (\d+), (\d+)\)')


def api_sources():
    for file in API.rglob("*.cs"):
        relative = file.relative_to(API)
        if relative.parts[0] not in ("obj", "bin"):
            yield relative
    # The API also compiles shared sources next to the project directory.
    project = ElementTree.parse(API / "Decisao.Core.Api.csproj")
    for item in project.findall(".//Compile[@Link][@Include]"):
        yield Path(item.attrib["Include"])


def check(generated):
    locations = set()
    for file in generated.rglob("Decisao.Core.Api.generated.cs"):
        if "DapperInterceptorGenerator" in str(file):
            for path, line, column in LOCATION.findall(file.read_text()):
                # CI may remap the checkout root in generated source locations.
                source = path.replace("\\", "/").split("/src/")[-1]
                locations.add((source, int(line), int(column)))
    problems = []
    calls = 0
    for relative in api_sources():
        file = (API / relative).resolve()
        source = file.relative_to(API.parent).as_posix()
        for number, line in enumerate(file.read_text().splitlines(), 1):
            if line.lstrip().startswith("//"):
                continue
            if DIRECT.search(line):
                problems.append(f"{relative}:{number} use Dapper.AOT for SQL commands")
            for match in QUERY.finditer(line):
                calls += 1
                if (source, number, match.start(1) + 1) not in locations:
                    problems.append(f"{relative}:{number} missing Dapper.AOT interceptor")
    if not calls or not locations:
        problems.append("Build with -p:EmitCompilerGeneratedFiles=true before checking interceptors")
    if problems:
        raise SystemExit("\n".join(problems))
    print(f"Verified {calls} intercepted queries and checked API source for direct commands")


if __name__ == "__main__":
    check(Path(sys.argv[1]) if len(sys.argv) > 1 else API / "obj/Release/net11.0/generated")
