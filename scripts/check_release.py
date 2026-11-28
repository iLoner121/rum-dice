"""Exercise the final release ZIP and write its checksum after verification."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import platform
import re
import shutil
import subprocess
import tempfile
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[1]
UPGRADE_FIXTURE = ROOT / "tests" / "release" / "previous-instance"


def snapshot(root):
    return {
        str(path.relative_to(root)): hashlib.sha256(path.read_bytes()).digest() if path.is_file() else None
        for path in root.rglob("*")
    }


def run(executable, cwd, *args, expect_success=True):
    result = subprocess.run(
        ["dotnet", str(executable), *args], cwd=cwd, capture_output=True,
        encoding="utf-8", errors="replace", timeout=30, check=False,
    )
    if (result.returncode == 0) != expect_success:
        raise RuntimeError(f"Unexpected exit code from {args[0]}: {result.returncode}")
    return result.stdout.strip()


def verify(archive, commit, version, rid):
    os_name = {"Linux": "linux", "Windows": "win", "Darwin": "osx"}.get(platform.system())
    arch = {"X64": "x64", "ARM64": "arm64"}.get(os.environ.get("RUNNER_ARCH", ""))
    if f"{os_name}-{arch}" != rid:
        raise RuntimeError(f"The runner must match {rid}; found {os_name}-{arch}")
    dotnet_info = subprocess.check_output(
        ["dotnet", "--info"], text=True, encoding="utf-8",
        env={**os.environ, "DOTNET_CLI_UI_LANGUAGE": "en"},
    )
    architecture = re.search(r"^\s*Architecture:\s*(\S+)", dotnet_info, re.MULTILINE)
    if not architecture or architecture[1].lower() != arch:
        raise RuntimeError(f"The .NET host must also run natively on {arch}")
    with tempfile.TemporaryDirectory(prefix="RumDice 验包 ") as tmp:
        root = Path(tmp)
        package = root / "package"
        with ZipFile(archive) as bundle:
            bundle.extractall(package)
        manifest = json.loads((package / "package-info.json").read_text(encoding="utf-8"))
        if manifest != {"commit": commit, "target": rid, "version": version, "channel": "release"}:
            raise RuntimeError("The archive manifest does not match the release")
        template = package / "AppSetting.json"
        if not template.is_file() or not (package / "File").is_dir():
            raise RuntimeError("Release requires the T3 configuration template and resources")
        if not (UPGRADE_FIXTURE / "AppSetting.json").is_file():
            raise RuntimeError("Release requires a sanitized previous-version instance fixture")
        executable = package / "RumDice.dll"
        first_run = root / "new instance"
        first_run.mkdir()
        shutil.copyfile(template, first_run / "AppSetting.json")
        previous = root / "previous instance"
        shutil.copytree(UPGRADE_FIXTURE, previous)
        outside = root / "external working directory"
        outside.mkdir()
        package_before = snapshot(package)
        for instance in (first_run, previous):
            before = snapshot(instance)
            for cwd in (package, outside, root):
                if run(executable, cwd, "--version") != version.removeprefix("v"):
                    raise RuntimeError("The application reported a different release version")
                run(executable, cwd, "check", "--instance-dir", str(instance))
                if snapshot(instance) != before or snapshot(package) != package_before:
                    raise RuntimeError("Offline checks modified the instance or package")
        # A valid package must actually read the explicitly selected instance configuration.
        (previous / "AppSetting.json").write_text("{", encoding="utf-8")
        run(executable, outside, "check", "--instance-dir", str(previous), expect_success=False)
    digest = hashlib.sha256(archive.read_bytes()).hexdigest()
    archive.with_suffix(".zip.sha256").write_text(f"{digest}  {archive.name}\n", encoding="ascii")
    print(f"Verified {archive.name}: {digest}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    parser.add_argument("--commit", required=True)
    parser.add_argument("--version", required=True)
    parser.add_argument("--rid", required=True)
    args = parser.parse_args()
    verify(args.archive, args.commit, args.version, args.rid)
