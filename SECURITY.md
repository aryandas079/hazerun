# Security Policy

## Supported Versions

| Version | Supported |
| --- | --- |
| `1.0.x` (latest release) | Yes |
| Older development builds | No |

## Reporting a Vulnerability

Please **do not** report security vulnerabilities through public GitHub issues.

Instead, report them privately using **GitHub Security Advisories**:
1. Go to `https://github.com/aryandas079/hazerun/security/advisories/new`
2. Include:
   - Affected version and Windows architecture (`x64` or `ARM64`)
   - Steps to reproduce or proof of concept
   - Impact assessment and any suggested fix

We aim to acknowledge reports within **72 hours** and coordinate a fix before public disclosure.

## Security Design Principles

- **HTTPS & Domain Allowlists:** Downloads enforce HTTPS and publisher/mirror domain allowlists.
- **Integrity Verification:** Downloaded ISO and archive images are verified using SHA-256/SHA-512 checksums before use.
- **Safe Extraction & Path Handling:** Archive extraction guards against zip-slip/path traversal; reparse points are rejected for owned disk operations.
- **Secret Protection:** Optional guest helper pairing secrets are stored using Windows DPAPI.
- **Redacted Diagnostics:** `events.log` records exception type names and timestamps only, omitting file paths, URLs, and raw error details.
- **No Silent Host Modifications:** HazeRun does not disable Windows security features, install kernel drivers, or modify boot configuration automatically.
