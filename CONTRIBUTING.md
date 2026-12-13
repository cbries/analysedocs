# Contributing

Contributions are welcome. For substantial changes, please open an issue to discuss the behavior first.
The UI and detailed user guide are in German; code identifiers are in English.

Do not include real documents, personal data, local paths, private hostnames, credentials, or
unsanitized logs in issues, pull requests, fixtures, or screenshots. Use synthetic test data.
Report security issues privately as described in [SECURITY.md](SECURITY.md).

For development, install .NET SDK 10 and Node.js 22.13+ or 24+. Build frontend assets with
`npm ci --prefix Web` and `npm --prefix Web run build`. Run the build and executable test runners
listed in [README.md](README.md#validation). Optional media integration tests require FFmpeg;
see [README.de.md](README.de.md#tests).

Keep changes focused, add tests for changed behavior, and document user-visible changes.
Do not introduce external services, CDNs, or telemetry without discussing the privacy implications.
