# Vespa.NET 4.0.0-preview.2

Follow-up to [PR #12](https://github.com/outmatic/Vespa.NET/pull/12). Each item includes its acceptance criteria.

- [x] 1. Preserve removal IDs in paged and JSONL visits. Distinguish tombstones from live documents without fields across both JSON paths and root visits.
- [x] 2. Reject conflicting streaming locations before sending HTTP requests, regardless of helper order or serialization mode.
- [x] 3. Detect mismatched Vespa and generated JSON field names at registration. Retain trimming support.
- [ ] 4. Expose routing ignores separately from ignored fields and count them in feeds. Preserve HTTP success semantics.
- [ ] 5. Reject typed retention policies bound to a different CLR model with the same document type before building the package.
- [ ] 6. Publish and execute trimmed and Native AOT smoke tests in CI against candidate packages.
- [ ] 7. Check Release builds, tests, packaged consumers and live Vespa coverage on 8.640.27 and 8.788.13. Record outstanding checks before tagging.

Protocol references: [visit removals](https://docs.vespa.ai/en/reference/api/document-v1.html#includeRemoves) and [routing headers](https://docs.vespa.ai/en/reference/api/document-v1.html#http-response-headers).
See the [release process](release-process.md) for independent SDK and connector tags.
