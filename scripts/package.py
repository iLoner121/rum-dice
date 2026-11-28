"""Produce a framework-dependent archive from MSBuild's publish output."""
import argparse
import json
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
from zipfile import ZIP_DEFLATED, ZipFile

ROOT = Path(__file__).resolve().parents[1]
RIDS = ("linux-x64", "linux-arm64", "win-x64", "win-arm64", "osx-x64", "osx-arm64")
VERSION = r"v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)"


def package(rid, commit, version):
    label = version or f"trial-{commit}"
    destination = ROOT / "artifacts" / "packages" / f"RumDice-{label}-{rid}.zip"
    destination.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=destination.parent) as scratch:
        output = Path(scratch) / "publish"
        command = [
            "dotnet", "publish", "RumDice.csproj", "-c", "Release", "-r", rid,
            "--no-self-contained", "-p:RumDicePackaging=true", "-p:RestoreLockedMode=true",
            f"-p:Version={version[1:] if version else '0.0.0-trial'}",
            f"-p:SourceRevisionId={commit}", "-o", str(output),
        ]
        subprocess.run(command, cwd=ROOT, check=True)
        for name in ("RumDice.dll", "RumDice.deps.json", "RumDice.runtimeconfig.json"):
            if not (output / name).is_file():
                raise RuntimeError(f"Publish output is missing {name}")
        (output / "package-info.json").write_text(json.dumps({
            "commit": commit, "target": rid, "version": version, "channel": "release" if version else "trial",
        }, indent=2) + "\n", encoding="utf-8")
        archive = Path(scratch) / destination.name
        with ZipFile(archive, "w", ZIP_DEFLATED) as bundle:
            for path in sorted(output.rglob("*")):
                if path.is_symlink():
                    raise RuntimeError(f"Unexpected symbolic link in publish output: {path}")
                if path.is_file():
                    bundle.write(path, path.relative_to(output))
        shutil.move(archive, destination)
    print(destination)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("rid", choices=RIDS)
    parser.add_argument("--commit", required=True)
    parser.add_argument("--version", help="Stable release version, such as v1.2.3; omit for a trial build.")
    args = parser.parse_args()
    if not re.fullmatch(r"[a-f0-9]{40}", args.commit):
        parser.error("--commit must be a full Git SHA")
    if args.version and not re.fullmatch(VERSION, args.version):
        parser.error("--version must be vMAJOR.MINOR.PATCH")
    actual = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip()
    if actual != args.commit:
        parser.error("--commit does not match the checked-out commit")
    package(args.rid, args.commit, args.version)
