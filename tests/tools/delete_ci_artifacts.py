#!/usr/bin/env python3
"""Delete selected GitHub Actions artifacts from the current workflow run."""

from __future__ import annotations

import argparse
import http.client
import json
import os
import sys
import time
import urllib.error
import urllib.request


MAX_ATTEMPTS = 3
RETRY_DELAY_SECONDS = 2


def call_github(request: urllib.request.Request):
    """Send a GitHub API request, retrying connections that drop before a reply."""
    for attempt in range(1, MAX_ATTEMPTS + 1):
        try:
            return urllib.request.urlopen(request, timeout=30)
        except urllib.error.HTTPError:
            raise
        except (http.client.HTTPException, OSError) as exc:
            # URLError and RemoteDisconnected both derive from OSError; HTTPError
            # is a definite answer and is never retried.
            if attempt == MAX_ATTEMPTS:
                raise
            print(f"Retrying GitHub API request after transient failure: {exc}", file=sys.stderr)
            time.sleep(RETRY_DELAY_SECONDS * attempt)


def request_json(url: str, token: str) -> dict:
    request = urllib.request.Request(
        url,
        headers={
            "Accept": "application/vnd.github+json",
            "Authorization": f"Bearer {token}",
            "X-GitHub-Api-Version": "2022-11-28",
        },
    )
    with call_github(request) as response:
        return json.loads(response.read().decode("utf-8"))


def delete_url(url: str, token: str) -> int:
    request = urllib.request.Request(
        url,
        method="DELETE",
        headers={
            "Accept": "application/vnd.github+json",
            "Authorization": f"Bearer {token}",
            "X-GitHub-Api-Version": "2022-11-28",
        },
    )
    try:
        with call_github(request) as response:
            return response.status
    except urllib.error.HTTPError as exc:
        if exc.code == 404:
            return exc.code
        raise


def jobs_allow_cleanup(run_url: str, token: str) -> bool:
    # A cancelled hosted job inside a reusable workflow can surface as
    # skipped in needs.*.result. Check the actual jobs before deleting inputs.
    page = 1
    seen = 0
    while True:
        data = request_json(f"{run_url}/jobs?filter=latest&per_page=100&page={page}", token)
        jobs = data["jobs"]
        for job in jobs:
            if job["status"] == "in_progress" and job["name"] == "Clean up intermediate evidence after successful validation":
                continue
            if job["conclusion"] not in ("success", "skipped"):
                print(f"Keeping retry artifacts for {job['name']} ({job['conclusion'] or job['status']})")
                return False
        seen += len(jobs)
        if seen == data["total_count"]:
            return seen > 0
        if len(jobs) < 100 or seen > data["total_count"]:
            return False
        page += 1


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repo", default=os.environ.get("GITHUB_REPOSITORY", ""))
    parser.add_argument("--run-id", default=os.environ.get("GITHUB_RUN_ID", ""))
    parser.add_argument("--token", default=os.environ.get("GITHUB_TOKEN", ""))
    parser.add_argument("--name", action="append", default=[])
    parser.add_argument("--prefix", action="append", default=[])
    parser.add_argument("--require-successful-jobs", action="store_true")
    args = parser.parse_args()

    if not args.repo or not args.run_id or not args.token:
        print("Missing repo, run-id, or token; skipping artifact cleanup")
        return 0

    wanted_names = set(args.name)
    wanted_prefixes = tuple(args.prefix)
    if not wanted_names and not wanted_prefixes:
        print("No artifact names or prefixes requested; skipping artifact cleanup")
        return 0

    run_url = f"https://api.github.com/repos/{args.repo}/actions/runs/{args.run_id}"
    if args.require_successful_jobs and not jobs_allow_cleanup(run_url, args.token):
        print("Skipping cleanup until all upstream jobs have succeeded or been skipped")
        return 0
    api_root = f"{run_url}/artifacts?per_page=100"
    deleted = 0
    page = 1
    while True:
        data = request_json(f"{api_root}&page={page}", args.token)
        artifacts = data.get("artifacts", [])
        if not artifacts:
            break
        for artifact in artifacts:
            name = str(artifact.get("name", ""))
            if name in wanted_names or any(name.startswith(prefix) for prefix in wanted_prefixes):
                artifact_id = artifact.get("id")
                if artifact_id is None:
                    continue
                status = delete_url(f"https://api.github.com/repos/{args.repo}/actions/artifacts/{artifact_id}", args.token)
                print(f"Deleted artifact {name} ({artifact_id}) status={status}")
                deleted += 1
        if len(artifacts) < 100:
            break
        page += 1

    print(f"Deleted {deleted} artifact(s)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
