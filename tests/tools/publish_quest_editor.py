"""Publish a checked Quest APK to the rolling editor-latest prerelease."""

import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys


TAG = "editor-latest"
APK = "ImmUnityEditor.apk"


def gh(*args):
    return subprocess.check_output(["gh", *args], text=True)


def api(path, method="GET", **fields):
    args = ["api", f"repos/{os.environ['GITHUB_REPOSITORY']}/{path}", "--method", method]
    for key, value in fields.items():
        args.extend(["-f", f"{key}={value}"])
    output = gh(*args)
    return json.loads(output) if output.strip() else None


def publish(apk):
    if os.environ["GITHUB_REF"] != "refs/heads/main" or apk.name != APK:
        raise ValueError("Only publish the Quest editor from main")
    sha = os.environ["GITHUB_SHA"]
    run = os.environ["GITHUB_RUN_ID"]
    repo = os.environ["GITHUB_REPOSITORY"]
    url = f"{os.environ['GITHUB_SERVER_URL']}/{repo}/actions/runs/{run}"
    notes = (f"Download `{APK}` to install the Quest editor preview. "
             "This build passes the Quest APK checks without waiting for full release validation.\n\n"
             f"Source commit `{sha}` · [Build details]({url})")
    with apk.open("rb") as stream:
        digest = hashlib.file_digest(stream, "sha256").hexdigest()
    if not gh("api", f"repos/{repo}/git/matching-refs/tags/{TAG}", "--jq",
              f'.[] | select(.ref == "refs/tags/{TAG}") | .ref').strip():
        gh("release", "create", TAG, str(apk), "--repo", repo, "--target", sha,
           "--title", "Quest Editor Preview", "--prerelease", "--latest=false", "--notes", notes)
        return

    release = api(f"releases/tags/{TAG}")
    if not release["prerelease"] or release["draft"] or release.get("immutable"):
        raise RuntimeError("Refusing to change a non-preview or immutable release")
    previous = api(f"git/ref/tags/{TAG}")["object"]["sha"]
    if previous != sha:
        status = api(f"compare/{previous}...{sha}?per_page=1")["status"]
        if status == "behind":
            print("A newer editor build is already published")
            return
        if status != "ahead":
            raise RuntimeError("The preview tag and build have diverged")

    # Keep the previous download live throughout the upload and digest check.
    suffix = f"{run}-{os.environ['GITHUB_RUN_ATTEMPT']}"
    staged = apk.with_name(f"editor-{suffix}.apk")
    apk.rename(staged)
    try:
        gh("release", "upload", TAG, str(staged), "--repo", repo)
    finally:
        staged.rename(apk)
    assets = api(f"releases/{release['id']}/assets?per_page=100")
    new = next(asset for asset in assets if asset["name"] == staged.name)
    old = next((asset for asset in assets if asset["name"] == APK), None)
    new_path = f"releases/assets/{new['id']}"
    if new.get("digest") != f"sha256:{digest}":
        api(new_path, "DELETE")
        raise RuntimeError("Uploaded editor APK digest mismatch")
    if old:
        old_path = f"releases/assets/{old['id']}"
        api(old_path, "PATCH", name=f"previous-{suffix}.apk")
    try:
        api(new_path, "PATCH", name=APK)
    except Exception:
        if old:
            api(old_path, "PATCH", name=APK)
        raise
    if previous != sha:
        api(f"git/refs/tags/{TAG}", "PATCH", sha=sha)
    api(f"releases/{release['id']}", "PATCH", body=notes, make_latest="false")
    if old:
        api(old_path, "DELETE")


if __name__ == "__main__":
    publish(Path(sys.argv[1]))
