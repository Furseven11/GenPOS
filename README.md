# TindahanMate POS (code name UniversalPOS)

**TindahanMate POS** by Fourseventechnology.com — *Your trusted partner in every sale.* The code, projects and
namespaces keep the internal name `UniversalPOS`; the Android app id stays `com.universalpos.app`.

Offline-first POS and business management for Android (ZCS Z108) and Windows, built with .NET 10 MAUI,
with an ASP.NET Core Cloud API on PostgreSQL for sync and monitoring.

- Start here: [`CLAUDE.md`](CLAUDE.md) (rules) and [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md).
- Local setup: [`docs/DEVELOPMENT.md`](docs/DEVELOPMENT.md).
- Current sprint: [`docs/SPRINT-01.md`](docs/SPRINT-01.md).
- Security and Philippine compliance requirements: [`docs/SECURITY.md`](docs/SECURITY.md), [`docs/COMPLIANCE-PH.md`](docs/COMPLIANCE-PH.md).

```powershell
dotnet tool restore
dotnet test UniversalPOS.CI.slnf
```
