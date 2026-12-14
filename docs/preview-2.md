# Vespa.NET 4.0.0-preview.2

Follow-up to [PR #12](https://github.com/outmatic/Vespa.NET/pull/12). Each item includes its acceptance criteria.

- [x] 1. Preserve removal IDs in paged and JSONL visits. Distinguish tombstones from live documents without fields across both JSON paths and root visits.
- [x] 2. Reject conflicting streaming locations before sending HTTP requests, regardless of helper order or serialization mode.
- [x] 3. Detect mismatched Vespa and generated JSON field names at registration. Retain trimming support.
- [x] 4. Expose routing ignores separately from ignored fields and count them in feeds. Preserve HTTP success semantics.
- [x] 5. Reject typed retention policies bound to a different CLR model with the same document type before building the package.
- [x] 6. Publish and execute trimmed and Native AOT smoke tests in CI against candidate packages.
- [x] 7. Check Release builds, tests, packaged consumers and live Vespa coverage on 8.640.27 and 8.788.13. Record outstanding checks before tagging.

Protocol references: [visit removals](https://docs.vespa.ai/en/reference/api/document-v1.html#includeRemoves) and [routing headers](https://docs.vespa.ai/en/reference/api/document-v1.html#http-response-headers).
See the [release process](release-process.md) for independent SDK and connector tags.

## SDK verification

The SDK targets .NET 8, 10 and 11. The release tag is `sdk-v4.0.0-preview.2`. VectorData and Agent Framework have independent release tags.

- Core unit tests passed on .NET 8 (1,809), 10 (1,810) and 11 (1,810), including segmented tensor values and one-byte HTTP reads.
- The packaged consumer ran with JSON reflection disabled in trimmed and Native AOT builds on all three runtimes on macOS Arm64.
- At `00b900e`, all 244 core integration cases passed on each runtime against Vespa 8.788.13 after rerunning timeouts and a Testcontainers startup failure. CI runs the full matrix against 8.640.27 and 8.788.13.

## Earlier verification at `b1240ed`

- Core unit tests passed on .NET 8 (1,787) and .NET 10 (1,788). Formatting passed.
- Installed-package tests passed on both frameworks for VectorData (238 per framework) and Agent Framework (45 per framework).
- The local macOS Arm64 consumer passed in trimmed and Native AOT mode on both frameworks. CI repeats these checks on Linux x64.
- [CI run 49109007811](https://github.com/outmatic/Vespa.NET/actions/runs/49109007811) passed on `b1240ed`. Core and Agent Framework passed on both pinned versions, and the VectorData live job passed. The Linux trimmed and Native AOT consumers also passed. The publish job was skipped.
- NuGet Audit reported no known vulnerabilities in direct or transitive dependencies across the 14 solution projects. The .NET 8 adapters require System.Text.Json 10.0.16. Agent Framework stays on 1.28.0 to retain .NET 8 support.
