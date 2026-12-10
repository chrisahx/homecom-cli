#!/usr/bin/env python3
"""Shared release validation, archiving, and credential-free executable smoke checks."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tarfile
import tempfile
import xml.etree.ElementTree as ET
import zipfile

ROOT = Path(__file__).resolve().parents[1]
RIDS = ("linux-x64", "linux-arm64", "osx-x64", "osx-arm64", "win-x64", "win-arm64")
VERSION = r"(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?"


def release_version(tag, component="cli"):
    prefix = "core-v" if component == "core" else "v"
    match = re.fullmatch(re.escape(prefix) + VERSION, tag)
    if not match:
        raise ValueError(f"Expected {prefix}MAJOR.MINOR.PATCH with an optional SemVer prerelease.")
    for identifier in (match.group(4) or "").split("."):
        if identifier.isdigit() and len(identifier) > 1 and identifier.startswith("0"):
            raise ValueError("Numeric prerelease identifiers must not have leading zeroes.")
    return tag[len(prefix):]


def third_party_notices(assets_path, rid):
    """Include supplied license/notice texts verbatim, plus a dependency license index."""
    assets = json.loads(assets_path.read_text(encoding="utf-8"))
    folders = [Path(p) for p in assets["packageFolders"]]
    packages = {name.lower(): data["path"] for name, data in assets["libraries"].items()
                if data["type"] == "package"}
    for framework in assets["project"]["frameworks"].values():
        for dep in framework.get("downloadDependencies", []):
            if dep["name"].lower() == f"microsoft.netcore.app.runtime.{rid}":
                version = dep["version"].strip("[]").split(",")[0].strip()
                packages[f'{dep["name"].lower()}/{version}'] = f'{dep["name"].lower()}/{version}'

    result = [
        "HomeCom standalone distribution: third-party dependency notices",
        "Generated from the restored packages for this build. Includes development-only dependencies.",
        "License expressions/URLs are an index, not a substitute for reviewing redistribution obligations.",
        "",
    ]
    for name, relative in sorted(packages.items()):
        package = next((folder / relative for folder in folders if (folder / relative).is_dir()), None)
        if package is None:
            raise ValueError(f"Missing restored package for notices: {name}")
        spec = next(package.glob("*.nuspec"))
        metadata = ET.parse(spec).getroot().find("{*}metadata")
        result.extend(["=" * 72, name])
        for field in ("authors", "copyright", "license", "licenseUrl", "projectUrl"):
            node = metadata.find("{*}" + field)
            if node is not None and node.text:
                result.append(f"{field}: {node.text}")
        license_node = metadata.find("{*}license")
        texts = {p for p in package.iterdir() if p.is_file()
                 and re.match(r"(?i)^(licen[sc]e|copying|notice|third.party.notice)", p.name)}
        if license_node is not None and license_node.get("type") == "file":
            texts.add(package / license_node.text)
        for text in sorted(texts):
            result.extend(["", f"--- {text.relative_to(package)} ---",
                           text.read_text(encoding="utf-8-sig"), ""])
    result.append((ROOT / "THIRD-PARTY-NOTICES").read_text(encoding="utf-8"))
    return "\n".join(result) + "\n"


def package_cli(args):
    release_version(args.tag)
    executable = "homecom.exe" if args.rid.startswith("win-") else "homecom"
    if not (args.publish / executable).is_file():
        raise ValueError(f"Missing executable: {args.publish / executable}")
    # A standalone archive must not silently omit a runtime dependency.
    unexpected = [p.name for p in args.publish.iterdir()
                  if p.name != executable and p.suffix.lower() not in (".pdb", ".xml")]
    if unexpected:
        raise ValueError(f"Standalone publish produced unexpected sidecars: {unexpected}")
    args.output.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory() as directory:
        stage = Path(directory)
        shutil.copy2(args.publish / executable, stage / executable)
        (stage / executable).chmod(0o755)
        (stage / "THIRD-PARTY-NOTICES.txt").write_text(
            third_party_notices(args.assets, args.rid), encoding="utf-8")
        if (ROOT / "LICENSE").is_file():
            shutil.copyfile(ROOT / "LICENSE", stage / "LICENSE")
        name = f"homecom-{args.tag}-{args.rid}"
        if args.rid.startswith("win-"):
            archive = args.output / (name + ".zip")
            with zipfile.ZipFile(archive, "w", zipfile.ZIP_DEFLATED) as bundle:
                for file in sorted(stage.iterdir()):
                    bundle.write(file, file.name)
        else:
            archive = args.output / (name + ".tar.gz")
            with tarfile.open(archive, "w:gz") as bundle:
                for file in sorted(stage.iterdir()):
                    bundle.add(file, arcname=file.name)
        print(archive)


def smoke(executable, version):
    executable = executable.resolve()
    with tempfile.TemporaryDirectory() as directory:
        home = Path(directory).resolve()
        env = {k: v for k, v in os.environ.items() if not k.startswith(("HOMECOM_", "DOTNET_"))}
        env.update(HOME=str(home), USERPROFILE=str(home), LOCALAPPDATA=str(home / "local"),
                   APPDATA=str(home / "roaming"), XDG_DATA_HOME=str(home / "data"),
                   HOMECOM_DATA_DIR=str(home / "state"),
                   DOTNET_ROOT=str(home / "no-dotnet"), DOTNET_MULTILEVEL_LOOKUP="0",
                   DOTNET_BUNDLE_EXTRACT_BASE_DIR=str(home / "extract"))
        for path in ("local", "roaming", "data"):
            (home / path).mkdir()

        def run(*command, code=0):
            result = subprocess.run([str(executable), *command], cwd=home, env=env,
                                    capture_output=True, text=True, timeout=60)
            if result.returncode != code or result.stderr:
                raise ValueError(f"Smoke failed: {command}: {result.returncode}\n{result.stdout}\n{result.stderr}")
            return result.stdout

        if run("--version").strip() != version:
            raise ValueError("Executable version does not match the release.")
        help_text = run("--help")
        if any(command not in help_text for command in ("devices", "energy", "circuits", "status", "info", "resources", "settings")):
            raise ValueError("CLI help is incomplete.")
        for command in ("energy", "circuits", "status", "info", "resources", "settings"):
            json.loads(run(command, "--help", "--json"))
            error = json.loads(run(command, "--json", code=2))
            if error["error"]["code"] != "invalid_arguments":
                raise ValueError("Missing explicit gateway was not refused.")
        json.loads(run("settings", "--section", "hot-water", "--include-schedules", "--device", "synthetic-offline", "--json", code=2))
        status = json.loads(run("auth", "status", "--json"))
        if status["data"]["state"] != "signed_out":
            raise ValueError("Expected signed-out status from an isolated SQLite database.")
        error = json.loads(run("settings", "--section", "heat-source", "--device", "synthetic-offline", "--json", code=3))
        if error["error"]["code"] != "authentication_or_permission_failure":
            raise ValueError("Expected the signed-out settings read to fail authentication.")
        json.loads(run("resources", "--device", "synthetic-offline", "--json"))
        json.loads(run("energy", "--date", "yesterday", "--device", "synthetic-offline", "--json", code=2))
        error = json.loads(run("get", "/system/info", "--json", code=2))
        if error["error"]["code"] != "invalid_arguments":
            raise ValueError("Missing explicit gateway was not refused.")


def checksums(directory):
    files = sorted(p for p in directory.iterdir() if p.name.endswith((".tar.gz", ".zip", ".nupkg")))
    if not files:
        raise ValueError("No release artifacts were produced.")
    with (directory / "SHA256SUMS").open("w", encoding="ascii", newline="\n") as output:
        for path in files:
            with path.open("rb") as source:
                digest = hashlib.file_digest(source, "sha256").hexdigest()
            output.write(f"{digest}  {path.name}\n")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    version = commands.add_parser("version")
    version.add_argument("tag")
    version.add_argument("--component", choices=("cli", "core"), default="cli")
    package = commands.add_parser("package-cli")
    package.add_argument("--tag", required=True)
    package.add_argument("--rid", choices=RIDS, required=True)
    package.add_argument("--publish", type=Path, required=True)
    package.add_argument("--output", type=Path, required=True)
    package.add_argument("--assets", type=Path, default=ROOT / "src/HomeCom.Cli/obj/project.assets.json")
    check = commands.add_parser("checksums")
    check.add_argument("directory", type=Path)
    test = commands.add_parser("smoke")
    test.add_argument("executable", type=Path)
    test.add_argument("--version", required=True)
    args = parser.parse_args()
    if args.command == "version":
        print(release_version(args.tag, args.component))
    elif args.command == "package-cli":
        package_cli(args)
    elif args.command == "checksums":
        checksums(args.directory)
    else:
        smoke(args.executable, args.version)


if __name__ == "__main__":
    main()
