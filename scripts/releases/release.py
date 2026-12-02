"""Prepare release artifacts and project the published changes into the wiki."""

import json
import os
import re
import subprocess
import sys
import time
import xml.etree.ElementTree as ET
import zipfile
from pathlib import Path, PurePosixPath
from urllib.error import HTTPError, URLError
from urllib.parse import quote
from urllib.request import urlopen


PROJECT = "VertexBPMN/VertexBPMN"
URL = f"https://github.com/{PROJECT}"
PACKAGES = ("VertexBPMN.Sdk", "VertexBPMN.Cli")
KINDS = {"fix": "Korrektur", "feature": "Neue Funktion", "breaking": "Inkompatible Änderung"}
VERSION = re.compile(r"v(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)", re.ASCII)


def git(*args):
    return subprocess.check_output(["git", *args], encoding="utf-8").rstrip("\n")


def version_key(tag):
    match = VERSION.fullmatch(tag)
    if not match:
        raise ValueError(f"Expected a stable vMAJOR.MINOR.PATCH tag: {tag}")
    return tuple(map(int, match.groups()))


def choose_tag(tags, at_commit, kind, requested=None):
    existing = [tag for tag in at_commit if VERSION.fullmatch(tag)]
    if len(existing) > 1:
        raise ValueError("Multiple stable release tags on one commit")
    if requested:
        version_key(requested)
        if existing != [requested]:
            raise ValueError("Release tag does not uniquely identify this checkout")
        return requested
    if existing:
        return existing[0]
    major, minor, patch = max((version_key(t) for t in tags if VERSION.fullmatch(t)), default=(0, 0, 0))
    if kind == "breaking":
        return f"v{major + 1}.0.0"
    if kind == "feature":
        return f"v{major}.{minor + 1}.0"
    return f"v{major}.{minor}.{patch + 1}"


def inferred_kind(title, labels):
    labels = {label["name"].lower() for label in labels}
    if labels & {"breaking", "breaking change", "semver:major"} or re.match(r"^[\w-]+(?:\([^)]*\))?!:", title):
        return "breaking"
    if labels & {"feature", "enhancement", "semver:minor"} or re.match(r"^feat(?:\([^)]*\))?:", title, re.I):
        return "feature"
    return "fix"


def changed_notes(base, sha):
    names = git("diff", "--diff-filter=A", "--no-renames", "--name-only", "-z", base, sha, "--", "docs/release-notes")
    return read_notes(names.split("\0"), sha)


def read_notes(names, sha):
    notes = []
    for name in names:
        if not name.endswith(".json"):
            continue
        note = json.loads(git("show", f"{sha}:{name}"))
        if not isinstance(note, dict) or set(note) - {"kind", "title", "description", "guide"} or note.get("kind") not in KINDS:
            raise ValueError(f"Invalid release note: {name}")
        for field in ("title", "description"):
            if not isinstance(note.get(field), str) or not note[field].strip() or "\n" in note[field] or "\r" in note[field]:
                raise ValueError(f"{name}: {field} must be a non-empty line")
        if "guide" in note:
            guide = note["guide"]
            if not isinstance(guide, str) or not re.fullmatch(r"docs/[\w./-]+\.md", guide) or ".." in PurePosixPath(guide).parts:
                raise ValueError(f"Invalid guide path in {name}")
            if git("cat-file", "-t", f"{sha}:{guide}") != "blob":
                raise ValueError(f"Missing guide in {name}")
            note["guide"] = f"{URL}/blob/{sha}/{quote(guide)}"
        notes.append(note)
    return notes


def merged_pr(sha, attempts=4):
    for attempt in range(attempts):
        pages = json.loads(subprocess.check_output(
            ["gh", "api", "--paginate", "--slurp", f"repos/{PROJECT}/commits/{sha}/pulls"], encoding="utf-8"))
        for page in pages:
            for pr in page:
                if (pr["merged_at"] and pr["base"]["ref"] == "master" and pr["base"]["repo"]["full_name"] == PROJECT
                        and pr["merge_commit_sha"] == sha):
                    return pr
        if attempt + 1 < attempts:
            time.sleep(5)
    return None


def dispatch_master_push(before, sha):
    subprocess.run(["git", "merge-base", "--is-ancestor", before, sha], check=True)
    commits = git("rev-list", "--reverse", "--first-parent", f"{before}..{sha}").splitlines()
    for commit in commits:
        parents = git("show", "-s", "--format=%P", commit).split()
        if commit == sha or len(parents) > 1 or merged_pr(commit):
            subprocess.run(["gh", "workflow", "run", "ci.yml", "--repo", PROJECT, "--ref", "master",
                            "-f", f"master_commit={commit}"], check=True)


def added_pr_notes(number):
    pages = json.loads(subprocess.check_output(
        ["gh", "api", "--paginate", "--slurp", f"repos/{PROJECT}/pulls/{number}/files"], encoding="utf-8"))
    return [f["filename"] for page in pages for f in page if f["status"] == "added"
            and f["filename"].startswith("docs/release-notes/")]


def markdown(text):
    return re.sub(r"([^\w\s])", r"\\\1", text)


def notes_markdown(record):
    lines = []
    for note in record["changes"]:
        line = f"- **{markdown(note['title'])}**"
        if note["description"]:
            line += " – " + markdown(note["description"])
        if note.get("guide"):
            line += f" [Anleitung]({note['guide']})"
        lines.append(line)
    if record.get("pr"):
        lines.extend(["", f"[Pull Request #{record['pr']}]({URL}/pull/{record['pr']})"])
    return "\n".join(lines) + "\n"


def write_json(path, data):
    path.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def plan(out, env):
    sha = env.get("SOURCE_SHA") or env["GITHUB_SHA"]
    if git("rev-parse", "HEAD") != sha:
        raise ValueError("Release checkout differs from the event commit")
    event = json.loads(Path(env["GITHUB_EVENT_PATH"]).read_text(encoding="utf-8"))
    name, ref = env["GITHUB_EVENT_NAME"], env["GITHUB_REF"]
    canonical = env["GITHUB_REPOSITORY"] == PROJECT
    requested = (event.get("inputs") or {}).get("master_commit")
    on_master = canonical and name == "workflow_dispatch" and ref == "refs/heads/master" and requested == sha
    manual = canonical and name == "push" and ref.startswith("refs/tags/v")
    pr = merged_pr(sha) if on_master else event.get("pull_request")
    parents = git("show", "-s", "--format=%P", sha).split()
    is_merge = on_master and (pr is not None or len(parents) > 1)
    if manual or on_master:
        subprocess.run(["git", "merge-base", "--is-ancestor", sha, "origin/master"], check=True)
    base = pr["base"]["sha"] if name == "pull_request" else None
    if not base or base == "0" * 40:
        base = parents[0]
    if on_master and pr and len(parents) == 1:
        # A rebase merge can add its note several commits before its final commit.
        changes = read_notes(added_pr_notes(pr["number"]), sha)
    else:
        changes = changed_notes(base, sha)
    title = pr["title"] if pr else git("show", "-s", "--format=%s", sha)
    kind = inferred_kind(title, pr["labels"] if pr else [])
    if not changes:
        changes.append({"kind": kind, "title": title, "description": ""})
    kind = max([kind, *(n["kind"] for n in changes)], key=list(KINDS).index)
    tag = choose_tag(git("tag", "--list").splitlines(), git("tag", "--points-at", sha).splitlines(),
                     kind, ref.removeprefix("refs/tags/") if manual else None)
    record = {"tag": tag, "sha": sha, "pr": pr["number"] if pr else None, "changes": changes}
    out.mkdir(parents=True, exist_ok=True)
    write_json(out / "release.json", record)
    (out / "release.md").write_text(notes_markdown(record), encoding="utf-8")
    with open(env["GITHUB_OUTPUT"], "a", encoding="utf-8") as outputs:
        print(f"version={tag[1:]}\npublish={str(is_merge or manual).lower()}", file=outputs)


def check_nuspec(data, package, record):
    meta = ET.fromstring(data).find("{*}metadata")
    if (meta is None or meta.findtext("{*}id") != package or meta.findtext("{*}version") != record["tag"][1:]
            or meta.find("{*}repository") is None or meta.find("{*}repository").get("commit") != record["sha"]):
        raise ValueError(f"Unexpected package identity, version or source commit for {package}")


def verify_packages(out, published=False):
    record = json.loads((out / "release.json").read_text(encoding="utf-8"))
    version = record["tag"][1:]
    expected = {f"{package}.{version}.nupkg" for package in PACKAGES}
    if {p.name for p in out.glob("*.nupkg")} != expected:
        raise ValueError("Expected exactly the SDK and CLI packages")
    for package in PACKAGES:
        with zipfile.ZipFile(out / f"{package}.{version}.nupkg") as archive:
            check_nuspec(archive.read(f"{package}.nuspec"), package, record)
        if published:
            package_id = package.lower()
            url = f"https://api.nuget.org/v3-flatcontainer/{package_id}/{version}/{package_id}.nuspec"
            for attempt in range(30):
                try:
                    with urlopen(url, timeout=15) as response:
                        check_nuspec(response.read(), package, record)
                    break
                except (URLError, TimeoutError) as error:
                    if attempt == 29 or isinstance(error, HTTPError) and error.code not in (404, 429, 500, 502, 503, 504):
                        raise
                    time.sleep(10)


def update_wiki(out, wiki):
    record = json.loads((out / "release.json").read_text(encoding="utf-8"))
    feed = wiki / "produktneuigkeiten.json"
    entries = json.loads(feed.read_text(encoding="utf-8")) if feed.exists() else []
    existing = next((entry for entry in entries if entry["tag"] == record["tag"]), None)
    if existing and existing["sha"] != record["sha"]:
        raise ValueError("This release version already belongs to another commit")
    if not existing:
        entries.append(record)
    entries.sort(key=lambda entry: version_key(entry["tag"]), reverse=True)
    write_json(feed, entries)
    page = ["# Produktneuigkeiten", ""]
    for entry in entries:
        tag = entry["tag"]
        page.extend([f"## [{tag}]({URL}/releases/tag/{tag})", "", notes_markdown(entry).rstrip(), ""])
    (wiki / "Produktneuigkeiten.md").write_text("\n".join(page), encoding="utf-8")
    for filename in ("Home.md", "_Sidebar.md"):
        path = wiki / filename
        content = path.read_text(encoding="utf-8")
        if "(Produktneuigkeiten)" not in content:
            path.write_text(content.rstrip() + "\n\n- [Produktneuigkeiten](Produktneuigkeiten)\n", encoding="utf-8")


if __name__ == "__main__":
    command, directory, *extra = sys.argv[1:]
    if command == "dispatch":
        dispatch_master_push(directory, extra[0])
    elif command == "plan":
        plan(Path(directory), os.environ)
    elif command in ("verify", "verify-published"):
        verify_packages(Path(directory), command == "verify-published")
    elif command == "wiki":
        update_wiki(Path(directory), Path(extra[0]))
    else:
        sys.exit(f"Unknown command: {command}")
