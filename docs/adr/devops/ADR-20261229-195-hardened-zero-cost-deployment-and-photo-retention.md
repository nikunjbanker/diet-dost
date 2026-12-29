# ADR-20261229-195: Hardened Zero-Cost Azure Deployment (`aca-free`), GHCR Public Supply Chain & 90-Day Photo Retention

> **Date / Timestamp**: 2026-12-29T17:30:00+05:30  
> **Status**: ACCEPTED  
> **Driver / Agent / Deciders**: `@nikunjbanker` & Antigravity AI Engineering  
> **Change Type**: ARCHITECTURE | SECURITY | DEVOPS  
> **Affected Subsystems**: `infra/dev/`, `.github/workflows/`, `Containerfile`, `Nutrition.WebGateway`, `Nutrition.Infrastructure`, `Nutrition.Domain`, `Nutrition.Application`, `Nutrition.Tools.DataMigrator`  
> **Associated PR & Stack**: Independent PR against `main` (pre-1 Jan 2027 cost cutover)  
> **Relevant SDDs & CFTs**: [`docs/sdd/05_devops_and_infrastructure.md`](../../sdd/05_devops_and_infrastructure.md), [`.agents/skills/diet-dost-azure-deployment/SKILL.md`](../../../.agents/skills/diet-dost-azure-deployment/SKILL.md)

---

## 1. Executive Summary & Change Rationale

* Eliminates four recurring monthly Azure charges (**Load Balancer ₹1,575.08**, **ACA 24/7 idle compute ₹873.89**, **ACR Basic ₹463.91**, **Standard Static Public IPv4 ₹314.96** = **₹3,227.84/mo**) before **1 January 2027** while keeping **100% backward compatibility** with `aca-standard`, `AzureSql`, and `Sqlite`.
* Switches the default hosting profile to **Hardened `aca-free`** (No-VNet ACA Consumption, `minReplicas: 0`, public `ghcr.io` images pinned by `@sha256:` digest with free GitHub Build Provenance Attestations, persistent `Standard_LRS` Azure Files ~31 MB with explicit `SMB3.1.1` / `AES-128-GCM;AES-256-GCM`).
* Adds an optional backup **`appservice-free`** Bicep module (`infra/dev/appservice.bicep`, Linux `F1` Free) with Cloudflare Origin Rule + constant-time `X-Origin-Verify` support.
* Introduces a tier-aware **90-day photo retention cleanup policy** (`PhotoRetentionDays = 90` for `Free`/`Basic`, `-1` unlimited for `Premium`/`SuperAdmin`) with a 7-day grace window, `DryRun = true` initial rollout, owner-scoped canonical path checks, symlink rejection, and a `100`-file batch cap.

---

## 2. Context and Problem Statement

Live audit of `diet-dost-dev` (`rg-dietdost-dev` + `ME_cae-dietdost-dev_rg-dietdost-dev_centralindia`) identified:
1. VNet-injected `cae-dietdost-dev` automatically provisions a billable `Standard` Load Balancer (`capp-svc-lb`, ₹1,575.08/mo) and Static Public IP (`capp-svc-lb-ip`, `20.244.73.45`, ₹314.96/mo).
2. `minReplicas: 1` runs `0.5 vCPU / 1.0 GiB` 24/7 (~₹873.89/mo), whereas 72 days of live Azure Monitor metrics (`2026-10-18` to `2026-12-29`) show `0.4%–1.1%` of the 2M req/mo free grant and `39.2%–81.7%` of the 100 hrs/mo compute grant under scale-to-zero.
3. Paid ACR Basic (`crdostdevskehxuagttzos`, ₹463.91/mo) is unnecessary because `nikunjbanker/diet-dost` is a public GitHub repository eligible for free `ghcr.io`.
4. Security-critic review uncovered live SMB drift (`protocolSettings.smb: {}`), root `Containerfile` with `chmod 777` & leaked `appsettings.Development.json`, hardcoded `"DietDost@Demo2026!"` fallbacks, mutable image tags & unpinned Trivy installer, plaintext XML Data Protection keys, `softDeleteRetentionInDays: 7`, unconditional `ForwardedHeadersOptions` clearing, and no Log Analytics daily cap or Azure budget alerts.

---

## 3. Decision Drivers

* Eliminate fixed compute, load balancer, registry, and static IP costs before 1 Jan 2027.
* Retain Azure Files (~31 MB) for food/progress photos and Data Protection keys without risking data loss.
* Enforce defense-in-depth at **₹0.00** incremental cost (zero regressions on existing `aca-standard` / `AzureSql` / `Sqlite` workflows).
* Keep `DeletePhotoAsync` zero-physical-delete semantics untouched for single-item soft deletes.

---

## 4. Considered Options

* **Option A (Selected — Hardened `aca-free`)**: No-VNet ACA Consumption (`minReplicas: 0`), public `ghcr.io` (`@sha256:` digest + provenance attestation), persistent Azure Files (`SMB3.1.1`), native Hostinger DNS + free Managed TLS (with recommended post-cutover Cloudflare Free + 15-yr Origin CA + `ipSecurityRestrictions`).
* **Option B (Selectable Backup — `appservice-free`)**: Azure App Service Linux `F1` Free + Cloudflare Free Proxy + Origin Rule Host rewrite + `X-Origin-Verify` constant-time header guard. Lacks Managed Identity/Key Vault refs and enforces 60 CPU-min/day + 3 CPU-min/5-min burst caps.
* **Option C (Rejected — Paid `B1` / `aca-standard`)**: Continues incurring ₹1,100–₹3,228/mo.

---

## 5. Decision Outcome

* Default `hostingTarget = 'aca-free'`, `enableVnet = false`, `enableAcr = false`, `enableStorage = true`, `minReplicas = 0`, `cpu = '0.5'`, `memory = '1.0Gi'`, `containerRegistry = 'ghcr'`, `databaseProvider = 'DocumentDb'`.
* All 11 adversarial security remediations codified in Bicep, `Containerfile`, middleware, Data Protection, and CI/CD pipelines.
* `PhotoRetentionCleanupService` registered as a `BackgroundService` (`DryRun = true`, `GracePeriodDays = 7`, `MaxFilesPerRun = 100`).

---

## 6. Consequences & Trade-Offs

### Positive Consequences:
* Saves **₹3,227.84/mo (~₹38,734/yr)** once legacy VNet-injected `cae-dietdost-dev`, ACR, VNet, and NSG are deleted.
* Fixes live SMB 3.1.1 encryption drift, root container execution, `appsettings.Development.json` exposure, unpinned Trivy, and silent JWT/SuperAdmin fallbacks.
* Preserves persistent `/app/data` uploads and Key Vault-wrapped Data Protection keys across scale-to-zero restarts.

### Negative Consequences / Accepted Trade-Offs:
* Recreating `cae-dietdost-dev` without VNet incurs a one-time ~5–15 min DNS/TLS cutover window.
* First request after idle (~15–30 min) incurs a ~5–15s cold start.
* Public `ghcr.io` image must be flipped to **Public** once by `@nikunjbanker`; fail-closed C1 requires `JWT_KEY`, `SUPER_ADMIN_EMAIL`, and `SUPER_ADMIN_PASSWORD` secrets in GitHub Environment `dev`.
* Azure Files 7-day share soft-delete retains purged photos for 7 days for accidental-delete recovery (document in DPDPA 2023 privacy notes).

---

## 7. Verification & Compliance Results

* **Automated Builds & Tests**:
  - `az bicep build` across `infra.bicep`, `app.bicep`, `appservice.bicep`, `main.bicep`, `documentdb.bicep`.
  - `dotnet test --configuration Release` (incl. `PhotoRetentionCleanupServiceTests`, `BicepIaCConfigurationContractTests`, `SecurityEnvironmentAndHeaderTests`).
  - `pwsh -File scripts/sync-adr-index.ps1 && pwsh -File scripts/verify-ai-security-defense.ps1 -Mode All`.
* **Sign-Off Status**: `ACCEPTED & IMPLEMENTED`
