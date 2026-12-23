"""Measure the Core report template with a fixed font set and optional system fonts."""
import argparse
import json
import os
import shutil
import statistics
import subprocess
import tempfile
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from time import perf_counter


def fixture(n):
    return dict(title="Posição de estoque", company="Benchmark LTDA", logo=False,
                landscape=False, footer="Emitido em 23/12/2026 por Benchmark",
                labels=["Código", "Descrição", "Unidade", "Quantidade", "Preço", "Total"],
                numeric=[False] * 3 + [True] * 3, totals=[], filters=[], notes=[],
                rows=[[f"P{i:05}", f"Peça de reposição {i}", "UN", "2,00", "10,00", "20,00"]
                      for i in range(n)])


def validate(pdf, n):
    text = subprocess.check_output(["pdftotext", "-layout", pdf, "-"], text=True)
    pages = [p for p in text.split("\f") if p.strip()]
    if not pages or any("Código" not in page or "Página" not in page for page in pages):
        raise ValueError("Missing header or footer")
    codes = [word for word in text.split() if word.startswith("P") and word[1:].isdigit()]
    if codes != [f"P{i:05}" for i in range(n)] or "Peça de reposição" not in text:
        raise ValueError("Missing or unordered rows")
    return text, len(pages)


def benchmark(fonts, work):
    template = Path(__file__).resolve().parents[2] / "core/src/Decisao.Core.Api/Templates/report.typ"
    shutil.copy(template, work)
    if not all((fonts / f).is_file() for f in ("DejaVuSans.ttf", "DejaVuSans-Bold.ttf")):
        raise ValueError("Pass a directory with DejaVu Sans regular and bold")
    env = {k: v for k, v in os.environ.items() if not k.startswith("TYPST_")}
    def compile_pdf(mode, filename):
        cmd = ["typst", "compile", "--format", "pdf", "--root", ".", "--jobs", "1",
               "--font-path", str(fonts)]
        if mode == "limited":
            cmd.append("--ignore-system-fonts")
        start = perf_counter()
        subprocess.run(cmd + ["report.typ", filename], cwd=work, env=env, check=True)
        return round(1000 * (perf_counter() - start), 3)

    for n in (1, 120, 1090):
        (work / "report.json").write_text(json.dumps(fixture(n)), encoding="utf8")
        times = {"system": [], "limited": []}
        for i in range(9):
            for mode in (list(times) if i % 2 == 0 else reversed(times)):
                elapsed = compile_pdf(mode, mode + ".pdf")
                if i:
                    times[mode].append(elapsed)
        text, pages = validate(work / "system.pdf", n)
        if validate(work / "limited.pdf", n) != (text, pages):
            raise ValueError("Extracted text or pagination changed")
        for mode, values in times.items():
            print(json.dumps(dict(rows=n, pages=pages, mode=mode, ms=values,
                                  median_ms=round(statistics.median(values), 3))), flush=True)


    files = [f"parallel-{i}.pdf" for i in range(24)]
    with ThreadPoolExecutor(4) as pool:
        start = perf_counter()
        samples = list(pool.map(lambda name: compile_pdf("limited", name), files))
        wall = (perf_counter() - start) * 1000
    for name in files:
        validate(work / name, 1090)
    print(json.dumps(dict(rows=1090, mode="limited", workers=4, ms=samples,
                          wall_ms=round(wall, 3), rps=round(1000 * len(samples) / wall, 2),
                          median_ms=round(statistics.median(samples), 3))))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("fonts", type=Path)
    args = parser.parse_args()
    with tempfile.TemporaryDirectory() as folder:
        benchmark(args.fonts.resolve(), Path(folder))
