"""Rebuild and install every Story Mode start pack the game has, plus the debuts, in one go.

Each date is built by snapshot.py in its own process (as `snapshot.py <date> --install`), so one
that fails does not stop the others; the run ends with which ones failed. Progress shows in this
window, and the full output of each build goes to cache/build_worlds.log.

Run:  .venv/Scripts/python build_worlds.py [date ...]   (default: every pack installed in the game)
"""
from __future__ import annotations

import re
import subprocess
import sys
import time
from pathlib import Path

import snapshot

HERE = Path(__file__).parent
STORY = snapshot.GAME / "plugins" / "RealismOverhaul" / "story"
LOG = HERE / "cache" / "build_worlds.log"


def main() -> None:
    dates = sys.argv[1:] or sorted(p.name for p in STORY.iterdir() if p.is_dir() and re.fullmatch(r"\d{4}-\d{2}-\d{2}", p.name))
    debuts = HERE / "out" / "debuts.json"
    (STORY / "debuts.json").write_bytes(debuts.read_bytes())
    print(f"installed debuts ({debuts.stat().st_size // 1024} KB)\n")
    failed, started = [], time.time()
    with open(LOG, "w", encoding="utf-8") as log:
        for i, date in enumerate(dates, 1):
            t = time.time()
            print(f"[{i:2}/{len(dates)}] {date} ...", end="", flush=True)
            r = subprocess.run([sys.executable, "snapshot.py", date, "--install"], cwd=HERE,
                               capture_output=True, text=True, encoding="utf-8", errors="replace")
            log.write(f"===== {date}\n{r.stdout}\n{r.stderr}\n")
            log.flush()
            summary = next((line for line in r.stdout.splitlines() if re.match(r"world on ", line)), "")
            if r.returncode:
                failed.append(date)
                print(f" FAILED ({r.stderr.strip().splitlines()[-1] if r.stderr.strip() else r.returncode})")
            else:
                print(f" ok in {time.time() - t:.0f}s  {summary.strip()}")
            left = (time.time() - started) / i * (len(dates) - i)
            print(f"        about {left / 60:.0f} min left", flush=True)
    print(f"\nFINISHED in {(time.time() - started) / 60:.0f} min" + (f"; failed: {', '.join(failed)}" if failed else "; all ok"))


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    main()

