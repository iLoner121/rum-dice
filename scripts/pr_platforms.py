"""Select native PR checks from the complete changed-file list and maintainer labels."""
import json
import os
from pathlib import Path
import re
import subprocess

PLATFORM_PATH = re.compile(
    r"(^|/)(install\w*|uninstall\w*|updat\w*|upgrad\w*|startup\w*|"
    r"bootstrap\w*|initializer\w*|datacenter\w*|coredata\w*|rumlogger\w*|"
    r"\w*(?:path|filelock|process|platform|lifecycle)\w*|"
    r"packag\w*|\w*release\w*|verify\w*|pr_platforms)([/.]|$)", re.IGNORECASE,
)


def platforms(paths, labels):
    required = {name for name in ("windows", "macos") if f"test:{name}" in labels}
    for path in paths:
        lower = path.lower()
        if lower.startswith("docs/") or lower.endswith(".md"):
            continue
        if (lower.startswith(".github/workflows/") or lower == "global.json"
                or lower.endswith((".csproj", ".props", ".targets", ".lock.json", ".sln", ".slnx"))
                or PLATFORM_PATH.search(lower)):
            required.update(("windows", "macos"))
        elif lower.endswith(".ps1"):
            required.add("windows")
        elif lower.endswith(".sh"):
            required.add("macos")
    return required


if __name__ == "__main__":
    changed = subprocess.check_output(["git", "diff", "--no-renames", "--name-only", "-z", "HEAD^1", "HEAD"])
    event = json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_text(encoding="utf-8"))
    labels = {label["name"] for label in event["pull_request"]["labels"]}
    required = platforms(os.fsdecode(changed).split("\0"), labels)
    with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
        for name in ("windows", "macos"):
            print(f"{name}={str(name in required).lower()}", file=output)
