# Vespa.NET 4.0.0-rc.1

The first release candidate covers `Vespa.NET.Models`, `Vespa.NET` and `Vespa.NET.Testcontainers`. VectorData and Agent Framework keep their independent versions. See the [migration guide](migration-4.0.md) for changes since 3.x.

## Changes since preview 2

- The default HTTP and feed policies skip retries for updates such as increments, appends and removals by array index. If a response is lost, check the stored value before resubmitting. Applications that replace the HTTP strategy control their own retries. [Retry rules](feed.md#automatic-retry-429--503)
- Document operations reject blank IDs and path segments equal to `.` or `..` locally. Embedded dots such as `product.42` remain valid.

## Regression checks

On Vespa 8.640.27 and 8.788.13, dropping the response after a successful increment produced one request and a stored value of one. Each server also passed 40 selection deletions with the expected count and all unrelated documents preserved. The integration test now waits for deletions to become visible to individual reads.

## Before tagging

1. Verify trimmed and Native AOT deployments and both connector consumers against the candidate packages. The [release process](release-process.md) describes the isolated SDK test.
2. Update the [changelog](../CHANGELOG.md) with the release date before merging. Check the [CI workflow](../.github/workflows/ci.yml) on the merged commit. Core integration tests cover .NET 8, 10 and 11 against both pinned Vespa versions. Check the connector and retrieval jobs as well.
3. Confirm that the three SDK packages resolve to `4.0.0-rc.1`. The tag `sdk-v4.0.0-rc.1` triggers publication after CI passes.
