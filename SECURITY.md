# Security Policy

## Scope & Threat Model
**Tizen SPM Kit** is a local-network utility designed exclusively for **trusted private LANs**. Its embedded HTTP server (`:8088`) intentionally has **no authentication or TLS** and must **never** be exposed to the public internet.

Built-in safeguards include:
- Strict `Content-Security-Policy` (`script-src 'self'`), `X-Frame-Options: DENY`, `X-Content-Type-Options: nosniff`
- DNS rebinding protection (`Host` header validation) and same-origin + loopback CORS enforcement
- Removable USB-only sandbox for file upload, directory creation, and deletion (`StorageAccessPolicy`)
- Zip-Slip, symlink (`realpath`), zip-bomb (`ExtractionBudget`), and concurrent upload limits

## Reporting a Vulnerability
If you discover a security vulnerability (such as path traversal outside allowed USB roots, XSS, arbitrary file read/write, or DoS bypass), please report it privately via **GitHub Security Advisories** ("Report a vulnerability" in the **Security** tab) rather than opening a public issue.

Please include:
- TV model and Tizen OS version
- Steps to reproduce or minimal proof of concept
- Affected endpoint or file
