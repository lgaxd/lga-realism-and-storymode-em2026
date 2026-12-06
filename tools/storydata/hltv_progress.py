"""A live view of hltv_fast.py's progress, for a terminal window. Ctrl+C to close."""
import json
import os
import time
from pathlib import Path

PROGRESS = Path(__file__).parent / "cache" / "hltv" / "fast_progress.json"


def bar(fraction: float, width: int = 40) -> str:
    filled = int(width * fraction)
    return "#" * filled + "-" * (width - filled)


while True:
    os.system("cls" if os.name == "nt" else "clear")
    print("HLTV players from the Internet Archive\n")
    if not PROGRESS.exists():
        print("waiting for hltv_fast.py to start...")
    else:
        try:
            p = json.loads(PROGRESS.read_text(encoding="utf-8"))
        except Exception:
            time.sleep(1)
            continue
        if p.get("phase") == "index":
            print(f"  step 1/2: newest nick of every player, from the Archive's index")
            print(f"  [{bar(p['page'] / p['pages'])}] page {p['page']}/{p['pages']}, {p['players']} players")
            print(f"\n  updated {p.get('updated')}")
            time.sleep(3)
            continue
        if p.get("label"):
            print(f"  {p['label']}")
        total = p.get("total") or 1
        done = p.get("done", 0) + p.get("fetched", 0)
        print(f"  [{bar(done / total)}] {done}/{total} ({done / total:.1%})")
        print(f"  read this run:     {p.get('fetched', 0)}  (with a team history: {p.get('with_teams', 0)})")
        print(f"  speed:             {p.get('rate_per_min', 0)} players/min")
        eta = p.get("eta_min")
        print(f"  time left:         {'-' if eta is None else f'{eta // 60:.0f}h {eta % 60:02.0f}min'}")
        print(f"  running for:       {p.get('elapsed_min', 0)} min")
        print(f"  for a second pass: {p.get('retry', 0)}   errors: {p.get('errors', 0)}   Archive pauses: {p.get('paused', 0)}")
        if p.get("paused_now"):
            print(f"\n  The Archive asked us to wait: resuming in {p['paused_now']}s")
        if p.get("finished"):
            print("\n  FINISHED")
        print(f"\n  updated {p.get('updated')}")
    time.sleep(3)
