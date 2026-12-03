"""Verify the Agent Framework integration against published or local candidate dependencies."""

import argparse
from pathlib import Path
import shutil
import subprocess
import tempfile
import xml.etree.ElementTree as ET
import zipfile

from package_verification import read_feed, require, restore_consumer, verify_candidate_restore


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("packages", type=Path)
    parser.add_argument("--candidate", action="store_true", help="Use the local feed for the core dependencies too")
    args = parser.parse_args()
    packages = args.packages.resolve()
    root = Path(__file__).resolve().parents[1]
    project = root / "src/Vespa.NET.AgentFramework"
    version = ET.parse(project / "Vespa.NET.AgentFramework.csproj").findtext(".//Version")
    package_id = "Vespa.NET.AgentFramework"
    feed = read_feed(packages, package_id, args.candidate)
    path, metadata = feed[package_id]
    with zipfile.ZipFile(path) as archive:
        require(metadata.findtext("id") == "Vespa.NET.AgentFramework", "Unexpected package ID.")
        require(metadata.findtext("version") == version, "Unexpected package version.")
        require(metadata.findtext("license") == "MIT", "Expected the MIT license.")
        require(metadata.findtext("readme") == "README.md", "Expected the package README.")
        require(archive.read("README.md") == (project / "README.md").read_bytes(), "Embedded README is out of date.")
        for framework in ("net8.0", "net10.0"):
            for extension in ("dll", "xml"):
                require(f"lib/{framework}/Vespa.NET.AgentFramework.{extension}" in archive.namelist(), "Missing assembly or API documentation.")
        groups = metadata.findall("dependencies/group")
        require(len(groups) == 2, "Expected two target framework groups.")
        globbing_version = next(item.get("Version") for item in ET.parse(root / "Directory.Packages.props").iter("PackageVersion")
                                if item.get("Include") == "Microsoft.Extensions.FileSystemGlobbing")
        for group in groups:
            dependencies = {d.get("id"): d.get("version") for d in group.findall("dependency")}
            require(set(dependencies) == {"Vespa.NET", "Microsoft.Agents.AI", "Microsoft.Extensions.FileSystemGlobbing"},
                    "Unexpected package dependencies.")
            require(dependencies["Microsoft.Extensions.FileSystemGlobbing"] == globbing_version,
                    "Unexpected file-system globbing dependency version.")
    runtimes = subprocess.check_output(["dotnet", "--list-runtimes"], text=True, timeout=30)
    require(all(f"Microsoft.NETCore.App {major}." in runtimes for major in (8, 10)), "Install .NET 8 and .NET 10 runtimes.")
    with tempfile.TemporaryDirectory(prefix="vespa-agent-package-") as temporary:
        consumer = Path(temporary)
        tests = root / "tests/Vespa.NET.AgentFramework.Tests"
        tree = ET.parse(tests / "Vespa.NET.AgentFramework.Tests.csproj")
        properties = tree.find("PropertyGroup")
        properties.remove(properties.find("TargetFramework"))
        ET.SubElement(properties, "TargetFrameworks").text = "net8.0;net10.0"
        ET.SubElement(properties, "LangVersion").text = "latest"
        for group in tree.findall("ItemGroup"):
            for item in list(group):
                if item.tag in ("ProjectReference", "None"):
                    group.remove(item)
                elif item.tag == "Compile" and "Include" in item.attrib:
                    item.set("Include", str((tests / item.get("Include")).resolve()))
        references = tree.find("ItemGroup")
        ET.SubElement(references, "PackageReference", Include=package_id)
        ET.SubElement(references, "PackageReference", Include="Microsoft.Extensions.VectorData.Abstractions")
        tree.write(consumer / "PackageTests.csproj")
        central = ET.parse(root / "Directory.Packages.props")
        ET.SubElement(central.find("ItemGroup"), "PackageVersion", Include=package_id, Version=f"[{version}]")
        central.write(consumer / "Directory.Packages.props")
        for source in tests.glob("*.cs"):
            if source.name not in ("LiveVespaTests.cs", "SamplePatternTests.cs"):
                shutil.copyfile(source, consumer / source.name)
        # NativeRetrievalTests exercises these sample classes against the packaged client.
        sample = root / "samples/Vespa.NET.AgentFramework"
        for filename in ("Article.cs", "DocumentationSearch.cs", "NativeRetrieval.cs"):
            shutil.copyfile(sample / filename, consumer / filename)
        cache = consumer / "packages"
        candidate_ids = (package_id, "Vespa.NET", "Vespa.NET.Models")
        restore_consumer(consumer, cache, packages, candidate_ids if args.candidate else (package_id,))
        if args.candidate:
            verify_candidate_restore(consumer, cache, packages, feed, candidate_ids)
        subprocess.run(["dotnet", "test", "PackageTests.csproj", "-c", "Release", "--no-restore", "--disable-build-servers",
                        "--", f"RunConfiguration.DotNetHostPath={shutil.which('dotnet')}", "RunConfiguration.TreatNoTestsAsError=true"],
                       cwd=consumer, check=True, timeout=300)
    print("Agent Framework package verified on .NET 8 and .NET 10. Nothing was published.")


if __name__ == "__main__":
    main()
