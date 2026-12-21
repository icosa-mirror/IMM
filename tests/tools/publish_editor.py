"""Publish independently checked Quest and Windows builds to the rolling editor prerelease."""

import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys


TAG = "editor-latest"
APK = "ImmUnityEditor.apk"
WINDOWS = "ImmUnityEditor-Windows.zip"
TITLE = "IMM Editor Preview"
PLATFORMS = {APK: "Quest", WINDOWS: "Windows OpenXR"}


def gh(*args):
    return subprocess.check_output(["gh", *args], text=True)


def api(path, method="GET", **fields):
    args = ["api", f"repos/{os.environ['GITHUB_REPOSITORY']}/{path}", "--method", method]
    for key, value in fields.items():
        args.extend(["-f", f"{key}={value}"])
    output = gh(*args)
    return json.loads(output) if output.strip() else None


def sources(notes):
    """The tag tracks the newest commit. Each download can advance separately."""
    result = {}
    for line in notes.splitlines():
        match = re.search(r"Source commit `([0-9a-f]{40})` · \[Build details\]\((https://[^)]+)\)", line)
        if match:
            # The original preview only carried the APK and had no platform prefix.
            result[WINDOWS if WINDOWS in line else APK] = match.groups()
    return result


def description(repo_url, builds):
    lines = ["Each platform updates as soon as its build completes.", ""]
    for filename, platform in PLATFORMS.items():
        if filename in builds:
            sha, url = builds[filename]
            lines.append(f"**{platform}** · [{filename}]({repo_url}/releases/download/{TAG}/{filename}) "
                         f"· Source commit `{sha}` · [Build details]({url})")
            lines.append("")
    return "\n".join(lines)


def compare(previous, sha):
    if previous == sha:
        return "identical"
    status = api(f"compare/{previous}...{sha}?per_page=1")["status"]
    if status not in ("ahead", "behind"):
        raise RuntimeError("The preview and build histories have diverged")
    return status


def publish(package):
    if os.environ["GITHUB_REF"] != "refs/heads/main" or package.name not in PLATFORMS:
        raise ValueError("Only publish checked editor packages from main")
    sha = os.environ["GITHUB_SHA"]
    run = os.environ["GITHUB_RUN_ID"]
    repo = os.environ["GITHUB_REPOSITORY"]
    repo_url = f"{os.environ['GITHUB_SERVER_URL']}/{repo}"
    with package.open("rb") as stream:
        digest = hashlib.file_digest(stream, "sha256").hexdigest()
    if not gh("api", f"repos/{repo}/git/matching-refs/tags/{TAG}", "--jq",
              f'.[] | select(.ref == "refs/tags/{TAG}") | .ref').strip():
        gh("release", "create", TAG, "--repo", repo, "--target", sha,
           "--title", TITLE, "--prerelease", "--latest=false", "--notes", "Uploading editor preview.")

    release = api(f"releases/tags/{TAG}")
    if not release["prerelease"] or release["draft"] or release.get("immutable"):
        raise RuntimeError("Refusing to change a non-preview or immutable release")
    previous = api(f"git/ref/tags/{TAG}")["object"]["sha"]
    direction = compare(previous, sha)
    builds = sources(release.get("body") or "")
    assets = api(f"releases/{release['id']}/assets?per_page=100")
    old = next((asset for asset in assets if asset["name"] == package.name), None)
    if old:
        source = builds.get(package.name, (previous, None))[0]
        if (direction if source == previous else compare(source, sha)) == "behind":
            print(f"A newer {PLATFORMS[package.name]} editor build is already published")
            return

    suffix = f"{run}-{os.environ['GITHUB_RUN_ATTEMPT']}{package.suffix}"
    staged = package.with_name(f"editor-{suffix}")
    package.rename(staged)
    try:
        gh("release", "upload", TAG, str(staged), "--repo", repo)
    finally:
        staged.rename(package)
    assets = api(f"releases/{release['id']}/assets?per_page=100")
    new = next(asset for asset in assets if asset["name"] == staged.name)
    new_path = f"releases/assets/{new['id']}"
    if new.get("digest") != f"sha256:{digest}":
        api(new_path, "DELETE")
        raise RuntimeError("Uploaded editor package digest mismatch")
    if old:
        old_path = f"releases/assets/{old['id']}"
        api(old_path, "PATCH", name=f"previous-{suffix}")
    try:
        api(new_path, "PATCH", name=package.name)
    except Exception:
        if old:
            api(old_path, "PATCH", name=package.name)
        raise
    if direction == "ahead":
        api(f"git/refs/tags/{TAG}", "PATCH", sha=sha)
    builds[package.name] = (sha, f"{repo_url}/actions/runs/{run}")
    api(f"releases/{release['id']}", "PATCH", name=TITLE, body=description(repo_url, builds), make_latest="false")
    if old:
        api(old_path, "DELETE")


if __name__ == "__main__":
    publish(Path(sys.argv[1]))
