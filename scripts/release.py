"""Run from the repository root with Python 3.10+. No third-party modules."""
import argparse
import json
from pathlib import Path
import re
import subprocess
import time
import xml.etree.ElementTree as ET
import zipfile

PROJECT = Path("AuraHud.csproj")
MANIFEST = Path("AuraHud.json")
BUILD = Path("bin/Release")
REPO = "https://github.com/viviox/AuraHud"
URL = REPO + "/releases/latest/download/AuraHud.zip"


def require(ok, message):
    if not ok:
        raise SystemExit(message)


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def write(path, data):
    path.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8", newline="\n")


def version_key(value):
    require(re.fullmatch(r"(?:0|[1-9][0-9]*)(?:\.(?:0|[1-9][0-9]*)){3}", value), "Expected four numeric version components")
    parts = tuple(map(int, value.split(".")))
    require(max(parts) <= 65534, "Version component too large")
    return parts


def release_notes(version):
    """Use exactly one player-facing README entry for both new and retried releases."""
    version_key(version)
    readme = Path("README.md").read_text(encoding="utf-8-sig")
    history = re.search(r"^## 更新记录\n(.*?)(?=^## |\Z)", readme, re.M | re.S)
    require(history, "Missing README update history")
    entries = re.findall(r"^### " + re.escape(version) + r"\n(.*?)(?=^### |\Z)",
                         history[1], re.M | re.S)
    require(len(entries) == 1, f"Expected one README entry for {version}")
    notes = entries[0].strip()
    sections = re.split(r"^#### (.+)$", notes, flags=re.M)
    headings = sections[1::2]
    order = ["新增", "优化", "修复", "升级注意"]
    require(not sections[0].strip() and headings and headings == [h for h in order if h in headings]
            and all(body.strip() for body in sections[2::2]), "Check README release headings and content")
    return notes + "\n"


def metadata():
    source = read(MANIFEST)
    version = ET.parse(PROJECT).findtext("./PropertyGroup/Version")
    version_key(version)
    for key, value in dict(Author="himarabit", Name="AuraHud", InternalName="AuraHud",
                           AssemblyVersion=version, ApplicableVersion="any", DalamudApiLevel=15,
                           RepoUrl=REPO, IconUrl="https://raw.githubusercontent.com/viviox/AuraHud/main/images/icon.png").items():
        require(source.get(key) == value, f"Incorrect manifest field: {key}")
    require(Path("images/icon.png").is_file(), "Missing repository icon")
    for key in ("Punchline", "Description", "Tags"):
        require(source.get(key), f"Missing {key}")
    return source


def package(output):
    source = metadata()
    generated = read(BUILD / MANIFEST)
    for key in source:
        require(source[key] == generated.get(key), f"Generated manifest mismatch: {key}")
    names = ["AuraHud.dll", "AuraHud.json"]
    with zipfile.ZipFile(output, "w", compression=zipfile.ZIP_DEFLATED) as archive:
        for name in names:
            archive.write(BUILD / name, name)
    with zipfile.ZipFile(output) as archive:
        require(archive.namelist() == names and archive.testzip() is None, "Invalid ZIP layout or CRC")
        require(archive.read(names[0])[:2] == b"MZ", "Missing PE header")
        require(json.loads(archive.read(names[1]))["DalamudApiLevel"] == 15, "Incorrect API level")
    print("Verified", output, source["AssemblyVersion"], names)


def index(output):
    item = metadata()
    item.update(DownloadLinkInstall=URL, DownloadLinkUpdate=URL, IsHide=False,
                IsTestingExclusive=False, LastUpdate=int(time.time()))
    write(output, [item])


def git(*args):
    return subprocess.check_output(["git", *args], text=True).strip()


def publish(version):
    old = metadata()["AssemblyVersion"]
    require(version_key(version) > version_key(old), "Increase the version")
    release_notes(version)
    require(git("branch", "--show-current") == "main" and not git("status", "--porcelain"),
            "Start on a clean main branch")
    tag = "v" + version
    git("fetch", "origin", "main", "--tags")
    require(git("rev-parse", "HEAD") == git("rev-parse", "FETCH_HEAD"), "Sync main with origin first")
    require(not git("tag", "--list", tag), "Tag already exists")
    for path, pattern in [(PROJECT, "<Version>{}</Version>"), (MANIFEST, '"AssemblyVersion": "{}"')]:
        text = path.read_text(encoding="utf-8")
        require(text.count(pattern.format(old)) == 1, f"Unexpected version field in {path}")
        path.write_text(text.replace(pattern.format(old), pattern.format(version)), encoding="utf-8", newline="\n")
    metadata()
    git("add", "--", str(PROJECT), str(MANIFEST))
    git("commit", "-m", "Release AuraHud " + tag)
    git("tag", tag)
    git("push", "--atomic", "origin", "main", "refs/tags/" + tag)
    print("Pushed", tag, "to trigger GitHub Actions")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    for name in ("pack", "index", "notes"):
        commands.add_parser(name).add_argument("output", type=Path)
    commands.add_parser("publish").add_argument("version")
    args = parser.parse_args()
    if args.command == "publish":
        publish(args.version)
    elif args.command == "notes":
        args.output.write_text(release_notes(metadata()["AssemblyVersion"]), encoding="utf-8", newline="\n")
    elif args.command == "pack":
        package(args.output)
    else:
        index(args.output)
