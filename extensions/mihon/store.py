"""Publish signed Mihon APKs and build the Pages extension catalogue."""

import argparse
import json
import re
import shutil
import subprocess
import sys
from datetime import datetime, timezone
from pathlib import Path

STORE_FILENAME = "extension-store.json"
APK_FILENAME = "yomifold-mihon.apk"
PACKAGE = "eu.kanade.tachiyomi.extension.all.yomiserver"
SOURCE_ID = 0x594F4D4953455256
VERSION = r"(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)"
RELEASE_TAG = re.compile(rf"mihon-({VERSION})(?:-[0-9]{{14}})?")
ROOT = Path(__file__).resolve().parents[2]


def output(*command):
    return subprocess.check_output(command, text=True)


def current_release(repository):
    pages = json.loads(output("gh", "api", "--paginate", "--slurp",
                              f"repos/{repository}/releases?per_page=100"))
    tags = [
        (tuple(map(int, match[1].split("."))), match[0])
        for page in pages for release in page
        if not release["draft"] and (match := RELEASE_TAG.fullmatch(release["tag_name"]))
    ]
    return max(tags)[1] if tags else None


def published_store(repository, tag):
    return json.loads(output("gh", "release", "download", tag, "--repo", repository,
                             "--pattern", STORE_FILENAME, "--output", "-"))


def inspect_apk(apk, build_tools):
    badging = output(build_tools / "aapt2", "dump", "badging", apk)
    package = re.search(r"^package: name='([^']+)' versionCode='([0-9]+)' versionName='([^']+)'", badging, re.M)
    certificate = output(build_tools / "apksigner", "verify", "--print-certs", apk)
    signers = set(re.findall(r"certificate SHA-256 digest: ([a-fA-F0-9]{64})", certificate))
    if not package or package[1] != PACKAGE or not re.fullmatch(VERSION, package[3]) or len(signers) != 1:
        raise ValueError("Expected a signed Yomi Server APK with a three-part Mihon version.")
    return int(package[2]), package[3], next(iter(signers)).lower()


def build_store(repository, site_url, version_code, version, signer, tag=None):
    github = f"https://github.com/{repository}"
    tag = tag or f"mihon-{version}"
    return {
        "name": "Yomifold",
        "badgeLabel": "Yomi",
        "signingKey": signer,
        "contact": {"website": site_url},
        "extensionList": {"extensions": [{
            "name": "Yomi Server",
            "packageName": PACKAGE,
            "resources": {
                "apkUrl": f"{github}/releases/download/{tag}/{APK_FILENAME}",
                "iconUrl": f"{site_url}yomifold.png",
            },
            "extensionLib": version.rsplit(".", 1)[0],
            "versionCode": version_code,
            "versionName": version,
            "contentWarning": "UNSPECIFIED",
            "sources": [{"id": SOURCE_ID, "name": "Yomi Server", "language": "all"}],
        }]},
    }


def extension_entry(store):
    extension, = store["extensionList"]["extensions"]
    return extension


def publish(args):
    apk = args.directory / APK_FILENAME
    version_code, version, signer = inspect_apk(apk, args.build_tools)
    current = current_release(args.repository)
    if current:
        previous = published_store(args.repository, current)
        if previous["signingKey"] != signer:
            raise ValueError("The signing certificate differs from the published extension.")
        previous_version_code = extension_entry(previous)["versionCode"]
        previous_version = extension_entry(previous)["versionName"]
        if previous_version == version and previous_version_code == version_code:
            print(f"{current} is already published.")
            return
        if version_code <= previous_version_code or tuple(map(int, version.split("."))) <= tuple(
            map(int, previous_version.split("."))
        ):
            raise ValueError("Increase the extension version name and code before publishing an update.")

    when = datetime.fromtimestamp(int(output("git", "show", "-s", "--format=%ct", args.commit)), timezone.utc)
    tag = f"mihon-{version}-{when:%Y%m%d%H%M%S}"
    store = build_store(args.repository, args.site_url, version_code, version, signer, tag)
    index = args.directory / STORE_FILENAME
    index.write_text(json.dumps(store, indent=2) + "\n", encoding="utf-8")
    notes = output(sys.executable, ROOT / "packaging" / "release-notes.py", "--commit", args.commit,
                   "--previous", current or "", "--repo", args.repository, "--url", f"https://github.com/{args.repository}",
                   "--path", "extensions/mihon/")
    notes += f"\n[Add the Yomi Server extension repository]({args.site_url})\n"
    subprocess.run(["gh", "release", "create", tag, str(apk), str(args.directory / "SHA256SUMS.txt"), str(index),
                    "--repo", args.repository, "--target", args.commit, "--prerelease", "--latest=false",
                    "--title", f"{when:%Y-%m-%d %H:%M:%S UTC} · Yomi Server extension {version}", "--notes-file", "-"],
                   input=notes, text=True, check=True)


def stage_site(args):
    shutil.copytree(ROOT / "website", args.directory)
    for filename in ("yomifold.png", "yomifold.svg"):
        shutil.copyfile(ROOT / "client" / "public" / filename, args.directory / filename)
    if tag := current_release(args.repository):
        store = published_store(args.repository, tag)
        extension = extension_entry(store)
        expected = build_store(args.repository, args.site_url, extension["versionCode"],
                               extension["versionName"], store["signingKey"], tag)
        if (extension["packageName"] != PACKAGE or extension["versionName"] != RELEASE_TAG.fullmatch(tag)[1]
                or extension["resources"]["apkUrl"] != extension_entry(expected)["resources"]["apkUrl"]):
            raise ValueError("The published catalogue does not point to this extension release.")
        (args.directory / STORE_FILENAME).write_text(json.dumps(expected, indent=2) + "\n", encoding="utf-8")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repository", required=True)
    parser.add_argument("--site-url", required=True)
    commands = parser.add_subparsers(dest="command", required=True)
    publish_cmd = commands.add_parser("publish")
    publish_cmd.add_argument("directory", type=Path)
    publish_cmd.add_argument("--build-tools", type=Path, required=True)
    publish_cmd.add_argument("--commit", required=True)
    stage_cmd = commands.add_parser("stage")
    stage_cmd.add_argument("directory", type=Path)
    args = parser.parse_args()
    args.site_url = args.site_url.rstrip("/") + "/"
    (publish if args.command == "publish" else stage_site)(args)


if __name__ == "__main__":
    main()
