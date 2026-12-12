# Changelog

Every entry is marked **minor** or **major**. A **major** change to an accredited version needs BIR
re-accreditation (docs/COMPLIANCE-PH.md). Nothing is accredited yet.

## 0.1.0 — Sprint 01 foundation (unreleased) — minor

- Solution scaffold (.NET 10, central package management, warnings as errors).
- Domain: Tenant, BusinessProfile, Branch, Device; Money/Quantity value objects (4 dp).
- Device: SQLCipher-encrypted SQLite with per-device key in SecureStorage, outbox written atomically with business
  rows, hash-chained append-only audit log, backup before migration.
- Cloud API: `/api/health` (PostgreSQL check), `/health` liveness, idempotent `POST /api/sync/push` into `sync.sync_inbox`.
- MAUI app: First-run ("Start offline" / "Link to account" placeholder) and Home (business, store, pending uploads,
  API status, scanner test). `com.universalpos.app` 0.1.0 (1). No invoice printing.
- Admin portal shell showing Cloud API health.
- CI (build, tests with PostgreSQL, vulnerable-package gate, MAUI Android + Windows build), CodeQL, Dependabot.
- Windows installer (Inno Setup, self-contained unpackaged, unsigned for test installs); app data in `%LOCALAPPDATA%`
  survives update, uninstall and reinstall. Windows Release builds are no longer trimmed. CI uploads the installer.
