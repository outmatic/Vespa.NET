"""Shared package inspection and isolated restore for adapter verification."""

import json
from pathlib import Path
import subprocess
import xml.etree.ElementTree as ET
import zipfile


CORE_PACKAGES = ("Vespa.NET.Models", "Vespa.NET", "Vespa.NET.Testcontainers")
ROOT = Path(__file__).resolve().parents[1]
FRAMEWORKS = tuple(ET.parse(ROOT / "Directory.Build.props").findtext(".//VespaTargetFrameworks").split(";"))


def require(condition, message):
    if not condition:
        raise ValueError(message)


def require_frameworks(groups, name):
    actual = sorted(group.get("targetFramework", "") for group in groups)
    require(actual == sorted(FRAMEWORKS), f"Unexpected dependency groups in {name}: {actual}")


def require_runtimes():
    runtimes = subprocess.check_output(["dotnet", "--list-runtimes"], text=True, timeout=30)
    for framework in FRAMEWORKS:
        version = framework.removeprefix("net")
        require(f"Microsoft.NETCore.App {version}." in runtimes, f"Install the .NET {version} runtime.")


def read_feed(feed, package_id, candidate):
    archives = sorted(feed.glob("*.nupkg"))
    if not candidate:
        require(len(archives) == 1, f"Pack only {package_id} into a clean directory.")
    packages = {}
    for path in archives:
        with zipfile.ZipFile(path) as archive:
            manifests = [name for name in archive.namelist() if name.endswith(".nuspec")]
            require(len(manifests) == 1, f"Expected one package manifest in {path.name}.")
            manifest = ET.fromstring(archive.read(manifests[0]))
        for element in manifest.iter():
            element.tag = element.tag.rsplit("}", 1)[-1]
        metadata = manifest.find("metadata")
        name = metadata.findtext("id")
        require(name not in packages, f"Expected a single version of {name} in {feed}.")
        packages[name] = (path, metadata)
    require(package_id in packages, f"Missing {package_id} in {feed}.")
    if candidate:
        for name in CORE_PACKAGES:
            require(name in packages, f"Candidate feed is missing {name}.")
        versions = {packages[name][1].findtext("version") for name in CORE_PACKAGES}
        require(len(versions) == 1, "Core candidate packages must share a version.")
        core_version = versions.pop()
        dependencies = {"Vespa.NET": "Vespa.NET.Models", "Vespa.NET.Testcontainers": "Vespa.NET"}
        if package_id not in CORE_PACKAGES:
            dependencies[package_id] = "Vespa.NET"
        for name, dependency in dependencies.items():
            groups = packages[name][1].findall("dependencies/group")
            require_frameworks(groups, name)
            for group in groups:
                declared = group.find(f"dependency[@id='{dependency}']")
                require(declared is not None and declared.get("version") == core_version,
                        f"{name} must depend on {dependency} {core_version} for {group.get('targetFramework')}.")
    return packages


def adapter_dependencies(group):
    dependencies = {item.get("id"): item.get("version") for item in group.findall("dependency")}
    # .NET 10 and later use the shared framework. The .NET 8 adapters need a patched NuGet version.
    if group.get("targetFramework") == "net8.0":
        versions = ET.parse(ROOT / "Directory.Packages.props")
        expected = versions.find(".//PackageVersion[@Include='System.Text.Json']").get("Version")
        require(dependencies.pop("System.Text.Json", None) == expected,
                f"Expected System.Text.Json {expected} on net8.0.")

    return dependencies


def restore_consumer(consumer, cache, feed, local_packages):
    config = ET.Element("configuration")
    sources = ET.SubElement(config, "packageSources")
    ET.SubElement(sources, "clear")
    ET.SubElement(sources, "add", key="local", value=str(feed))
    ET.SubElement(sources, "add", key="nuget.org", value="https://api.nuget.org/v3/index.json")
    mapping = ET.SubElement(config, "packageSourceMapping")
    local = ET.SubElement(mapping, "packageSource", key="local")
    for name in local_packages:
        ET.SubElement(local, "package", pattern=name)
    ET.SubElement(ET.SubElement(mapping, "packageSource", key="nuget.org"), "package", pattern="*")
    ET.ElementTree(config).write(consumer / "NuGet.Config")
    subprocess.run(
        ["dotnet", "restore", "PackageTests.csproj", "--configfile", "NuGet.Config", "--packages", str(cache)],
        cwd=consumer, check=True, timeout=300,
    )


def verify_candidate_restore(consumer, cache, feed, packages, package_ids):
    assets = json.loads((consumer / "obj/project.assets.json").read_text())
    for framework in FRAMEWORKS:
        targets = assets["targets"][framework]
        for name in package_ids:
            version = packages[name][1].findtext("version")
            identity = f"{name}/{version}"
            require(targets.get(identity, {}).get("type") == "package", f"{framework} did not resolve {identity}.")
            assembly = f"lib/{framework}/{name}.dll"
            for asset in ("compile", "runtime"):
                require(assembly in targets[identity].get(asset, {}), f"Expected {assembly} for {asset}.")
            metadata = json.loads((cache / name.lower() / version / ".nupkg.metadata").read_text())
            require(Path(metadata["source"]).resolve() == feed, f"{identity} was restored from another feed.")
            print(f"{framework} {identity} (local candidate)", flush=True)
