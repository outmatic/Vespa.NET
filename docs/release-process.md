# Release process

After the 4.0 merge, use `main` for 4.x releases and `release/3.x` for 3.x hotfixes.
Each branch carries its own [CI workflow](../.github/workflows/ci.yml).
GitHub reads the workflow at the pushed ref. For a pull request, it uses the PR merge ref and matches the branch filter against the target branch.

## Core packages

`Vespa.NET.Models`, `Vespa.NET` and `Vespa.NET.Testcontainers` share the version in `Directory.Build.props`.
For example, `VersionPrefix=4.0.0` and `VersionSuffix=preview.1` produce `4.0.0-preview.1`.
Remove the suffix for the stable release. At the commit to release, check the resolved version:

```sh
dotnet msbuild src/Vespa.NET/Vespa.NET.csproj -nologo -getProperty:PackageVersion
```

Tag that commit with exactly `v<PackageVersion>`, for example `v4.0.0-preview.1`.
The 4.x publish job compares the tag with each core package version before packing.
NuGet.org package versions are immutable. Ship a correction under a new patch version and a new tag.

## Connectors on main

VectorData and Agent Framework set their versions independently in their own project files.
The core tag publishes the three core packages only.

- VectorData publishes automatically when a push to `main` increases its project version **and** both `Vespa.NET` and `Vespa.NET.Models` at the required version appear in NuGet's flat-container index. The version check compares the commits before and after that push.
- If the core preview appears after the connector bump was merged, a later push with the same connector version leaves `version_changed=false`. Use the manual VectorData dispatch once the core is available.
- Agent Framework publishes by manual dispatch from `main` after verification against the published dependencies.

Run the command for the connector being released:

```sh
gh workflow run ci.yml --ref main -f publish_vector_data=true
gh workflow run ci.yml --ref main -f publish_agent_framework=true
```

## 3.x hotfixes

`release/3.x` starts at `b4be512`, which includes 3.x source added after the 3.1.1 release.

1. Branch from the current `release/3.x`. Commit the fix and the next patch `VersionPrefix` together (for example, `3.1.1` to `3.1.2`).
2. Open a PR targeting `release/3.x`. Merge after CI passes and confirm the maintenance push passes, including both live connector jobs.
3. Check `PackageVersion` at the merged commit and tag it `v<version>`. The 3.x workflow matches `v*`; the maintainer must verify the exact version before pushing the tag.
4. The tag starts CI. The 3.x core publish job waits for `build-and-test` and publishes Models, the client and Testcontainers. Both live connector jobs run on the maintenance push and skip tag pushes.

## Forward-port a hotfix to 4.x

Branch from current `main` and run `git cherry-pick --no-commit <hotfix-commit>`.
Preserve the 4.x version settings when resolving the 3.x patch bump. Adapt the fix and its regression test to the 4.x APIs.
Review the staged diff, run the affected tests, and commit with the original hotfix SHA in the message. Open a PR against `main`.
