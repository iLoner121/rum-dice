"""Attach the verified artifacts to a draft for the requested commit."""
import hashlib
import json
from pathlib import Path
import re
import subprocess
import sys
import tempfile
from zipfile import ZipFile

from package import RIDS, VERSION


def gh(*args):
    return subprocess.check_output(["gh", *args], text=True)


def check_assets(directory, version, commit):
    archives = [directory / f"RumDice-{version}-{rid}.zip" for rid in RIDS]
    checksums = [path.with_suffix(".zip.sha256") for path in archives]
    if set(directory.iterdir()) != set(archives + checksums):
        raise RuntimeError("Expected one archive and checksum for each release target")
    for rid, archive, checksum in zip(RIDS, archives, checksums):
        expected = hashlib.sha256(archive.read_bytes()).hexdigest()
        if checksum.read_text(encoding="ascii").strip() != f"{expected}  {archive.name}":
            raise RuntimeError(f"Checksum mismatch: {archive.name}")
        with ZipFile(archive) as bundle:
            manifest = json.loads(bundle.read("package-info.json"))
        if manifest != {"commit": commit, "target": rid, "version": version, "channel": "release"}:
            raise RuntimeError(f"Release manifest mismatch: {archive.name}")
    return archives + checksums


def draft(directory, version, commit):
    assets = check_assets(directory, version, commit)
    if gh("api", f"repos/{{owner}}/{{repo}}/git/matching-refs/tags/{version}",
          "--jq", f'.[] | select(.ref == "refs/tags/{version}") | .ref').strip():
        raise RuntimeError(f"Tag {version} already exists; refusing to reuse it")
    releases = json.loads(gh("api", "repos/{owner}/{repo}/releases", "--paginate", "--slurp"))
    matches = [release for page in releases for release in page if release["tag_name"] == version]
    if not matches:
        subprocess.run(["gh", "release", "create", version, "--target", commit, "--draft",
                        "--generate-notes", *(str(path) for path in assets)], check=True)
        return
    if len(matches) != 1 or not matches[0]["draft"] or matches[0]["target_commitish"] != commit:
        raise RuntimeError(f"Release {version} already exists with a different state or commit")
    existing = {asset["name"] for asset in matches[0]["assets"]}
    if existing - {path.name for path in assets}:
        raise RuntimeError("The draft has unexpected assets")
    with tempfile.TemporaryDirectory() as temp:
        for path in assets:
            if path.name in existing:
                gh("release", "download", version, "--pattern", path.name, "--dir", temp)
                if (Path(temp) / path.name).read_bytes() != path.read_bytes():
                    raise RuntimeError(f"Draft asset differs from the verified file: {path.name}")
        missing = [str(path) for path in assets if path.name not in existing]
        if missing:
            subprocess.run(["gh", "release", "upload", version, *missing], check=True)


if __name__ == "__main__":
    directory, version, commit = sys.argv[1:]
    if not re.fullmatch(VERSION, version) or not re.fullmatch(r"[0-9a-f]{40}", commit):
        raise SystemExit("Expected vMAJOR.MINOR.PATCH and a full commit SHA")
    draft(Path(directory), version, commit)
