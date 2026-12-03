#!/usr/bin/env python3
"""Render the changes between two releases from their merged PRs and commits."""

import argparse
import json
import re
import subprocess
import sys

MERGE = re.compile(r"^Merge pull request #(\d+)\b")
SQUASH = re.compile(r"\(#(\d+)\)$")


def git(*args):
    return subprocess.check_output(["git", *args], text=True).strip()


def pull_request(repository, number):
    result = subprocess.run(["gh", "api", f"repos/{repository}/pulls/{number}"],
                            text=True, capture_output=True, check=False)
    if result.returncode:
        print(f"Could not get PR #{number}. Using the commits in the release.", file=sys.stderr)
        return None
    return json.loads(result.stdout)


def describe_commits(commit, repository_url):
    parents = git("show", "-s", "--format=%P", commit).split()
    revision = f"{parents[0]}..{commit}" if len(parents) > 1 else commit
    args = [] if len(parents) > 1 else ["-1"]
    rows = git("log", *args, "--no-merges", "--reverse", "--format=%H%x1f%s%x1f%b%x1e", revision)
    for row in rows.split("\x1e"):
        if not row.strip():
            continue
        sha, subject, body = row.strip("\n").split("\x1f", 2)
        yield f"- {subject} ([{sha[:7]}]({repository_url}/commit/{sha}))"
        if body.strip():
            yield "\n".join(f"  {line}" for line in body.strip().splitlines())


def notes(commit, previous, repository, repository_url, release_pr=None):
    revision = f"{previous}..{commit}" if previous else commit
    history = git("log", "--first-parent", "--reverse", "--format=%H%x1f%s", revision)
    yield "## Changes in this release"
    if previous:
        yield f"[Compare with {previous}]({repository_url}/compare/{previous}...{commit})"
    if not history:
        yield "There are no source changes since the previous release."
    emitted = set()
    for entry in history.splitlines():
        sha, subject = entry.split("\x1f", 1)
        match = MERGE.match(subject) or SQUASH.search(subject)
        number = match[1] if match else release_pr if sha == commit else None
        if number and number in emitted:
            continue
        if number:
            emitted.add(number)
            pull = pull_request(repository, number)
            title = (pull or {}).get("title") or subject
            yield f"### {title}\n\n[PR #{number}]({repository_url}/pull/{number})"
            body = ((pull or {}).get("body") or "").strip()
            if body:
                yield body
            if len(body.splitlines()) < 2:
                yield "\n".join(describe_commits(sha, repository_url))
        else:
            yield "\n".join(describe_commits(sha, repository_url))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--commit", required=True)
    parser.add_argument("--previous", default="")
    parser.add_argument("--repo", required=True)
    parser.add_argument("--url", required=True)
    parser.add_argument("--pr", default="")
    args = parser.parse_args()
    print("\n\n".join(notes(args.commit, args.previous, args.repo, args.url, args.pr)))
