"""Publish and run a reflection-disabled consumer against the local SDK archives."""

import argparse
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

from package_verification import FRAMEWORKS, read_feed, restore_consumer, verify_candidate_restore


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("packages", type=Path)
    args = parser.parse_args()
    feed = args.packages.resolve()
    packages = read_feed(feed, "Vespa.NET", True)
    version = packages["Vespa.NET"][1].findtext("version")
    with tempfile.TemporaryDirectory(prefix="vespa-publish-") as directory:
        consumer = Path(directory) / "consumer"
        consumer.mkdir()
        cache = Path(directory) / "packages"
        shutil.copyfile(Path(__file__).resolve().parents[1] / "tests/PackageSmoke/Program.cs", consumer / "Program.cs")
        (consumer / "PackageTests.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFrameworks>{';'.join(FRAMEWORKS)}</TargetFrameworks>
    <OutputType>Exe</OutputType>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <JsonSerializerIsReflectionEnabledByDefault>false</JsonSerializerIsReflectionEnabledByDefault>
    <RestorePackagesPath>../packages</RestorePackagesPath>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Vespa.NET" Version="[{version}]" />
  </ItemGroup>
</Project>""")
        ids = ("Vespa.NET", "Vespa.NET.Models")
        restore_consumer(consumer, cache, feed, ids)
        verify_candidate_restore(consumer, cache, feed, packages, ids)
        for framework in FRAMEWORKS:
            for mode in ("PublishTrimmed", "PublishAot"):
                output = consumer / "out" / framework / mode
                subprocess.run(["dotnet", "publish", "PackageTests.csproj", "-c", "Release", "-f", framework,
                                "--use-current-runtime", "--self-contained", "true", f"-p:{mode}=true",
                                "-p:ILLinkTreatWarningsAsErrors=true", "-o", str(output)],
                               cwd=consumer, check=True, timeout=360)
                binary = "PackageTests.exe" if os.name == "nt" else "PackageTests"
                subprocess.run([output / binary], cwd=output, check=True, timeout=30)
                print(f"{framework} {mode} passed", flush=True)


if __name__ == "__main__":
    main()
