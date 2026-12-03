"""Report the connector release version and reject version downgrades."""

import argparse
import os
from pathlib import Path
import re
import subprocess
import xml.etree.ElementTree as ET


PROJECT = "src/Vespa.NET.VectorData/Vespa.NET.VectorData.csproj"
NUMBER = r"(?:0|[1-9][0-9]*)"
IDENTIFIER = rf"(?:{NUMBER}|[0-9]*[A-Za-z-][0-9A-Za-z-]*)"
VERSION = re.compile(rf"({NUMBER})\.({NUMBER})\.({NUMBER})(?:-({IDENTIFIER}(?:\.{IDENTIFIER})*))?")


def read_version(contents):
    version = ET.fromstring(contents).findtext(".//Version")
    match = VERSION.fullmatch(version or "")
    if not match:
        raise ValueError("The connector release must have an explicit major.minor.patch version with an optional prerelease suffix.")
    major, minor, patch, suffix = match.groups()
    # NuGet compares numeric labels numerically and text labels case-insensitively.
    labels = []
    if suffix:
        for label in suffix.split("."):
            labels.append((0, int(label)) if label.isdigit() else (1, label.lower()))
    return version, (int(major), int(minor), int(patch), suffix is None, labels)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--previous-ref", default="", help="Base commit for a pull request or push")
    args = parser.parse_args()
    root = Path(__file__).resolve().parents[1]
    version, current = read_version((root / PROJECT).read_text())
    changed = False
    if args.previous_ref:
        previous_xml = subprocess.check_output(
            ["git", "show", f"{args.previous_ref}:{PROJECT}"], cwd=root, text=True
        )
        previous_version, previous = read_version(previous_xml)
        if current < previous:
            raise ValueError(f"Connector version cannot decrease from {previous_version} to {version}.")
        changed = current > previous
        print(f"Connector version: {previous_version} -> {version}")
    output = f"version={version}\nversion_changed={str(changed).lower()}\n"
    print(output, end="")
    if output_path := os.environ.get("GITHUB_OUTPUT"):
        with open(output_path, "a") as stream:
            stream.write(output)


if __name__ == "__main__":
    main()
