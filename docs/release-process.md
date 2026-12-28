# Release process

Use `main` for 4.x after the 4.0 merge and `release/3.x` for 3.x hotfixes.
GitHub uses the workflow at the pushed ref. Each release branch carries its own [CI workflow](../.github/workflows/ci.yml).

## Choose the release tag

| Release | Tag example | NuGet packages in publication order | Branch line |
| --- | --- | --- | --- |
| SDK | `sdk-v4.0.0-rc.1` | `Vespa.NET.Models`, `Vespa.NET`, `Vespa.NET.Testcontainers` | 3.x and 4.x |
| VectorData | `vectordata-v3.0.0-preview.1` | `Vespa.NET.VectorData` | 4.x |
| Agent Framework | `agentframework-v2.0.0-preview.1` | `Vespa.NET.AgentFramework` | 4.x |

The SDK projects share `VersionPrefix` and `VersionSuffix` in `Directory.Build.props`.
For the first release candidate, `4.0.0` and `rc.1` produce `4.0.0-rc.1`. Remove the suffix for the stable release.
Each connector sets its own version in its project file.

## Verify a candidate locally

Pack the solution into a new empty directory. From the repository root, run `python3 scripts/verify-sdk-publish.py <directory>` with a Native AOT toolchain installed. The script restores the local SDK in isolation and executes a trimmed and a Native AOT consumer on all three target frameworks. See the [RC 1 checklist](rc-1.md) for the live matrix and package checks.

## Publish from a reviewed commit

1. Merge the version and release notes into the appropriate branch. Check out the merged commit.
2. Read the selected project's `PackageVersion`. The tag suffix must match it exactly. CI checks all three project versions for an SDK tag.
3. For a new core dependency, release the SDK first. Wait until the required client version appears in NuGet's index before tagging either connector. A connector update against an already published client needs only its own tag.
4. Push the chosen tag. For example, these commands release VectorData:

```sh
dotnet msbuild src/Vespa.NET.VectorData/Vespa.NET.VectorData.csproj -nologo -getProperty:PackageVersion
git tag vectordata-v3.0.0-preview.1
git push origin refs/tags/vectordata-v3.0.0-preview.1
```

Each supported tag runs the branch's full CI, including live tests and consumer tests of the packed candidates.
A connector release also tests the selected archive against dependencies restored from nuget.org.
CI uploads the selected archives with their SHA-256 checksums. The publish job verifies the download and pushes those same files in dependency order using NuGet trusted publishing for `ci.yml`.
Branch pushes, pull requests and manual runs run checks only. The historical `v<version>` tags select no release in this workflow.

If a dependency is still indexing, rerun the failed tag workflow once it appears.
If an SDK upload stops partway through publication, rerun the failed job. It skips package versions already uploaded.
NuGet.org versions are immutable. Publish a correction with a new version and a new tag.

## 3.x hotfixes and forward ports

1. Branch from `release/3.x`, which started at `b4be512`. Commit the fix and the next patch `VersionPrefix` together.
2. Merge the reviewed PR into `release/3.x` and check CI on the merged commit. For version 3.1.2, push `sdk-v3.1.2` to release the three core packages together.
3. For the forward port, branch from `main` and run `git cherry-pick --no-commit <hotfix-commit>`. Keep the 4.x version settings, adapt the fix and its regression test to 4.x, and run the affected tests.
4. Commit with the hotfix SHA in the message and open a PR against `main`.
