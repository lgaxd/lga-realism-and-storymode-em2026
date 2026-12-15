"""Install the EM2026 match server into Counter-Strike: Source (Features/CsSource.cs).

Downloads Metamod:Source and SourceMod (1.12, Windows), unpacks them into cstrike/, compiles
em2026.sp (and its bot director) with SourceMod's compiler and installs it, with the maps'
navigation data (navdata.py). Metamod's loader is left switched off
(addons/metamod.vdf.em2026): the mod switches it on only while it runs a match (64-bit
cstrike_win64.exe, -insecure, offline), so normal Counter-Strike: Source play is untouched.

    python tools/css/install.py [--css "<path to Counter-Strike Source>"]
"""
from __future__ import annotations

import argparse
import io
import shutil
import subprocess
import sys
import urllib.request
import zipfile
from pathlib import Path

DEFAULT_CSS = Path(r"C:\Program Files (x86)\Steam\steamapps\common\Counter-Strike Source")
DROPS = {
    "Metamod:Source": "https://mms.alliedmods.net/mmsdrop/1.12/",
    "SourceMod": "https://sm.alliedmods.net/smdrop/1.12/",
}
LATEST = {"Metamod:Source": "mmsource-latest-windows", "SourceMod": "sourcemod-latest-windows"}
HERE = Path(__file__).parent
UA = {"User-Agent": "em2026-css-installer"}


def fetch(url: str) -> bytes:
    with urllib.request.urlopen(urllib.request.Request(url, headers=UA), timeout=120) as r:
        return r.read()


def unpack(name: str, cstrike: Path) -> None:
    base = DROPS[name]
    file = fetch(base + LATEST[name]).decode().strip()
    print(f"{name}: {file}")
    with zipfile.ZipFile(io.BytesIO(fetch(base + file))) as z:
        for info in z.infolist():
            target = cstrike / info.filename
            if info.is_dir():
                target.mkdir(parents=True, exist_ok=True)
                continue
            # Keep the user's own SourceMod settings if there are any.
            if target.exists() and target.suffix in (".cfg", ".ini") and "configs" in target.parts:
                continue
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(z.read(info))


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--css", type=Path, default=DEFAULT_CSS)
    args = ap.parse_args()
    cstrike = args.css / "cstrike"
    if not (args.css / "cstrike.exe").exists():
        sys.exit(f"Counter-Strike: Source not found at {args.css} (use --css)")

    for name in DROPS:
        unpack(name, cstrike)

    addons = cstrike / "addons"
    # Metamod's own loaders would load it in every game: switch them off, keep ours for the mod.
    for vdf in addons.glob("metamod*.vdf"):
        vdf.replace(vdf.with_name(vdf.name + ".off"))
    (addons / "metamod.vdf.em2026").write_text(
        '"Plugin"\n{\n\t"file"\t"addons/metamod/bin/win64/server"\n}\n', encoding="utf-8")

    sm = addons / "sourcemod"
    scripting = sm / "scripting"
    for source in HERE.glob("*.sp"):  # the plugin and its director
        shutil.copy2(source, scripting / source.name)
    spcomp = scripting / "spcomp.exe"
    out = sm / "plugins" / "em2026.smx"
    result = subprocess.run([str(spcomp), "em2026.sp", f"-o{out}"], cwd=scripting, capture_output=True, text=True)
    print(result.stdout.strip())
    if result.returncode != 0 or not out.exists():
        print(result.stderr)
        sys.exit("compiling em2026.sp failed")
    (sm / "data" / "em2026").mkdir(parents=True, exist_ok=True)
    print(f"installed: {out}")
    # The maps' positions and lineups (harness.py --survey finds them; record.py records them).
    maps = sm / "data" / "em2026" / "maps"
    maps.mkdir(parents=True, exist_ok=True)
    for source in (HERE / "maps").glob("*.json"):
        shutil.copy2(source, maps / source.name)
        print(f"map data: {source.name}")
    # The maps' navigation meshes, for the director.
    subprocess.run([sys.executable, str(HERE / "navdata.py"), "--css", str(args.css)], check=True)


if __name__ == "__main__":
    main()
