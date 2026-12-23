"""Compare isolated Native AOT executables against the same Typst fixture."""
import argparse
import json
import os
import statistics
import subprocess
import tempfile
from pathlib import Path
from time import perf_counter

from typst_bench import fixture, validate


def probe(binary, fonts, work):
    (work / "fonts").symlink_to(fonts, target_is_directory=True)
    env = dict(os.environ, LANG="C.UTF-8", LC_ALL="C.UTF-8")

    def run(arg):
        output = subprocess.check_output([binary, arg], cwd=work, text=True, env=env)
        return list(map(float, output.splitlines()))

    for n in (1, 120, 1090):
        (work / "report.json").write_text(json.dumps(fixture(n)), encoding="utf8")
        start = perf_counter()
        run("1")
        cold = round((perf_counter() - start) * 1000, 2)
        values = run("9")[1:]
        _, pages = validate(work / "sample.pdf", n)
        print(json.dumps(dict(rows=n, pages=pages, cold_ms=cold, ms=values,
                              median_ms=round(statistics.median(values), 3))), flush=True)

    wall, peak, *samples = run("parallel")
    if len(samples) != 24:
        raise ValueError("Incomplete parallel run")
    for i in range(len(samples)):
        validate(work / f"parallel-{i}.pdf", 1090)
    print(json.dumps(dict(rows=1090, workers=4, ms=samples, wall_ms=wall,
                          peak_rss_mib=round(peak / 1048576, 2),
                          rps=round(1000 * len(samples) / wall, 2),
                          median_ms=round(statistics.median(samples), 3))))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("binary", type=Path)
    parser.add_argument("fonts", type=Path)
    args = parser.parse_args()
    with tempfile.TemporaryDirectory() as folder:
        probe(args.binary.resolve(), args.fonts.resolve(), Path(folder))
