#!/usr/bin/env python3
"""Render the changes between two releases from their merged PRs and commits."""

import argparse
import json
import re
import subprocess
import sys

MERGE = re.compile(r"^Merge pull request #(\d+)\b")
SQUASH = re.compile(r"\(#(\d+)\)$")
SECTIONS = ("New features", "Changes", "Fixes", "Breaking changes")
SECTION_NAMES = {name.lower(): name for name in SECTIONS}
HEADING = re.compile(r"^(#{1,6})[ \t]+(.+?)(?:[ \t]+#+)?[ \t]*$")
FENCE = re.compile(r"^ {0,3}(`{3,}|~{3,})")


def markdown_lines(body):
    fence = None
    for line in body.splitlines():
        marker = FENCE.match(line)
        if fence:
            if marker and marker[1].startswith(fence) and not line[marker.end():].strip():
                fence = None
            yield line, None
        else:
            if marker:
                fence = marker[1]
            yield line, HEADING.match(line)


def explicit_changes(body):
    sections = {}
    name = None
    level = 0
    for line, heading in markdown_lines(body):
        if heading and len(heading[1]) <= level:
            name = None
        if heading and name is None:
            section = SECTION_NAMES.get(heading[2].lower())
            if section:
                name, level = section, len(heading[1])
                sections.setdefault(name, [])
                continue
        if name:
            sections[name].append(line)
    return {name: "\n".join(lines).strip() for name, lines in sections.items() if any(line.strip() for line in lines)}


def category(title, pull=None):
    names = set()
    for label in (pull or {}).get("labels") or []:
        name = re.sub(r"^(?:type|kind)[\s:/-]+", "", label["name"].lower())
        names.add(name)
    if names & {"breaking", "breaking change", "breaking changes"} or "!" in title.partition(":")[0] and ":" in title:
        return "Breaking changes"
    if names & {"bug", "fix", "bugfix", "regression", "stability"}:
        return "Fixes"
    if names & {"feature", "new feature", "new features"}:
        return "New features"
    if names & {"enhancement", "change", "performance", "ui", "ux"}:
        return "Changes"
    if re.match(r"^(?:fix|correct|repair|resolve|prevent)\b", title, re.I):
        return "Fixes"
    if re.match(r"^(?:feat|add|introduce|implement|enable|support)\b", title, re.I):
        return "New features"
    return "Changes"


def nest_headings(body):
    return "\n".join("#### " + heading[2] if heading and len(heading[1]) < 4 else line
                     for line, heading in markdown_lines(body))


def git(*args):
    # Keep the field and record separators when the last commit body is empty.
    return subprocess.check_output(["git", *args], text=True).rstrip("\r\n")


def pull_request(repository, number):
    result = subprocess.run(["gh", "api", f"repos/{repository}/pulls/{number}"],
                            text=True, capture_output=True, check=False)
    if result.returncode:
        print(f"Could not get PR #{number}. Using the commits in the release.", file=sys.stderr)
        return None
    return json.loads(result.stdout)


def associated_pull(repository, commit):
    result = subprocess.run(["gh", "api", f"repos/{repository}/commits/{commit}/pulls"],
                            text=True, capture_output=True, check=False)
    if result.returncode or not result.stdout.strip():
        return None
    return next((pull for pull in json.loads(result.stdout)
                 if pull.get("merged_at") and pull.get("merge_commit_sha") == commit), None)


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


def notes(commit, previous, repository, repository_url, release_pr=None, paths=()):
    revision = f"{previous}..{commit}" if previous else commit
    history = git("log", "--first-parent", "--reverse", "--format=%H%x1f%s", revision, "--", *paths)
    if previous:
        yield f"[Compare with {previous}]({repository_url}/compare/{previous}...{commit})"
    entries = {name: [] for name in SECTIONS}
    emitted = set()
    for entry in history.splitlines():
        sha, subject = entry.split("\x1f", 1)
        match = MERGE.match(subject) or SQUASH.search(subject)
        number = match[1] if match else release_pr if sha == commit else None
        pull = associated_pull(repository, sha) if not number else None
        if pull is not None:
            number = str(pull["number"])
        if number and number in emitted:
            continue
        if number:
            emitted.add(number)
            pull = pull or pull_request(repository, number)
            title = (pull or {}).get("title") or subject
            heading = f"### {title}\n\n[PR #{number}]({repository_url}/pull/{number})"
            body = ((pull or {}).get("body") or "").strip()
            changes = explicit_changes(body)
            if not changes:
                if len(body.splitlines()) < 2:
                    body = "\n\n".join(filter(None, [body, "\n".join(describe_commits(sha, repository_url))]))
                changes = {category(title, pull): body}
            for section, detail in changes.items():
                entries[section].append(heading + "\n\n" + nest_headings(detail))
        else:
            entries[category(subject)].append(nest_headings("\n".join(describe_commits(sha, repository_url))))

    for section, details in entries.items():
        if section == "Breaking changes" and not details:
            continue
        yield f"## {section}"
        yield from details or ["No entries in this release."]


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--commit", required=True)
    parser.add_argument("--previous", default="")
    parser.add_argument("--repo", required=True)
    parser.add_argument("--url", required=True)
    parser.add_argument("--pr", default="")
    parser.add_argument("--path", action="append", default=[])
    args = parser.parse_args()
    print("\n\n".join(notes(args.commit, args.previous, args.repo, args.url, args.pr, args.path)))
