"""Collect the verified archives for one release tag in publication order."""

import argparse
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import xml.etree.ElementTree as ET
import zipfile


RELEASES = {
    "sdk": ("Vespa.NET.Models", "Vespa.NET", "Vespa.NET.Testcontainers"),
    "vectordata": ("Vespa.NET.VectorData",),
    "agentframework": ("Vespa.NET.AgentFramework",),
}


def internal_dependencies(archive, package, version):
    with zipfile.ZipFile(archive) as packed:
        manifest = ET.fromstring(packed.read(f"{package}.nuspec"))
    metadata = manifest.find("{*}metadata")
    if metadata.findtext("{*}id") != package or metadata.findtext("{*}version") != version:
        raise ValueError(f"Unexpected package identity in {archive.name}.")

    return {(dep.attrib["id"], dep.attrib["version"]) for dep in metadata.findall(".//{*}dependency")
            if dep.attrib["id"] == "Vespa.NET" or dep.attrib["id"].startswith("Vespa.NET.")}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("tag")
    parser.add_argument("feed", type=Path)
    parser.add_argument("destination", type=Path)
    args = parser.parse_args()
    prefix, _, tagged_version = args.tag.partition("-v")
    packages = RELEASES.get(prefix)
    if not packages or not tagged_version:
        parser.error(f"Unknown release tag: {args.tag}")

    archives = []
    included = set()
    for package in packages:
        project = f"src/{package}/{package}.csproj"
        version = subprocess.check_output(
            ["dotnet", "msbuild", project, "-nologo", "-getProperty:PackageVersion"], text=True
        ).strip()
        if tagged_version != version:
            parser.error(f"{args.tag} does not match {package} {version}. Expected {prefix}-v{version}.")

        archive = args.feed / f"{package}.{version}.nupkg"
        for name, required in sorted(internal_dependencies(archive, package, version)):
            if name in packages:
                if (name, required) not in included:
                    parser.error(f"The release must include {name} {required} before {package}.")
            else:
                url = f"https://api.nuget.org/v3-flatcontainer/{name.lower()}/index.json"
                index = subprocess.check_output(["curl", "--fail", "--silent", "--show-error", "--retry", "3", url])
                if required.lower() not in json.loads(index)["versions"]:
                    parser.error(f"Release {name} {required} and wait for NuGet indexing before releasing {package}.")
        archives.append(archive)
        included.add((package, version))

    args.destination.mkdir()
    with (args.destination / "SHA256SUMS").open("w") as manifest:
        for archive in archives:
            staged = args.destination / archive.name
            shutil.copyfile(archive, staged)
            digest = hashlib.sha256(staged.read_bytes()).hexdigest()
            manifest.write(f"{digest}  {archive.name}\n")
            print(f"{args.tag} -> {archive.name}")


if __name__ == "__main__":
    main()
