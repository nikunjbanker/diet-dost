---
name: diet-dost-azure-deployment
description: Authoritative Azure cloud deployment, SQLite zero-data-loss persistence, custom domain SSL binding, and CI/CD automation guide for Diet-Dost (.NET 11, Aspire, SQLite).
---

<!--
  Copyright (c) 2026 diet-dost and/or its contributors.
  Licensed under the "GNU Affero General Public License v3.0 only" and
  the "Server Side Public License, v 1"; you may not use this file except
  in compliance with, at your election, the "GNU Affero General Public
  License v3.0 only" or the "Server Side Public License, v 1".
-->

# Azure Cloud Deployment & SQLite Zero-Data-Loss Specification: Diet-Dost

> **Host Runtime**: .NET 11 (`net11.0`) on Linux Container  
> **Database**: SQLite 3.x (Single-writer embedded engine)  
> **Target Cloud**: Microsoft Azure (Azure Container Apps, Azure App Service, or Azure Linux VM)  
> **Security Baseline**: TLS 1.3, Zero Hardcoded Secrets, Managed Identity, DPDPA 2023 & OWASP ASVS  

---

## 1. Executive Summary: Azure Files vs. Azure Blob Storage for SQLite

When deploying Diet-Dost (.NET 11, SQLite) to Azure without virtual machines, understanding the difference between **Azure Files** and **Azure Blob Storage** is critical to preventing silent database corruption or data loss:

### 1.1 The Critical Distinction: Block Storage (Blob) vs. File System (Files)
- **Azure Blob Storage (Anti-Pattern for Live SQLite Database)**:
  - Azure Blob Storage is an **object store** accessed via REST HTTP APIs (GetBlob, PutBlock). It does **NOT** provide a POSIX-compliant file system with random-access byte-range file locking (`fcntl` / `flock`).
  - Running SQLite directly on Azure Blob Storage is an anti-pattern. If you download the database on startup and re-upload on shutdown, **any container crash, restart, or scale event causes catastrophic data loss** of all writes since startup. BlobFuse also lacks the synchronous POSIX advisory locking required by SQLite transactions.
  - **Where Azure Blob Storage Shines**: Storing user-uploaded photos (`uploads/meals`, `uploads/progress`) and archiving automated transaction-safe database backups (`sqlite3 .backup`).
- **Azure Files (Mandatory for Live SQLite Database)**:
  - Azure Files provides a true **network file share (SMB 3.0 / NFS 4.1)**. It can be mounted directly into Azure Container Apps (`/app/data`) and is the underlying storage for Azure App Service (`/home`).
  - SQLite can open real OS file descriptors, seek arbitrary byte offsets, and commit ACID transactions directly to disk.
  - **Guaranteed Persistence**: When the container restarts, crashes, or updates to a new container image revision, the database and uploads in Azure Files remain completely untouched.

### 1.2 Architecture Comparison Matrix (No-VM Options)

| Architecture Dimension | Option A: ACA + Azure Files (DB) & Azure Blob (Media) (Recommended Hybrid) | Option B: ACA + Azure Files Alone (All-in-One Share) | Option C: Azure App Service Linux (B1 Basic / F1 Free) |
| :--- | :--- | :--- | :--- |
| **Compute Engine** | Serverless MicroVM (Azure Container Apps) | Serverless MicroVM (Azure Container Apps) | Managed Web App PaaS (App Service Plan) |
| **Database Storage** | Azure Files SMB Share mounted to `/app/data` | Azure Files SMB Share mounted to `/app/data` | Persistent `/home` (Azure Files backed) |
| **Media / Photo Storage** | Azure Blob Storage (`dietdost-media`) | Azure Files SMB Share (`/app/data/uploads`) | Persistent `/home/data/uploads` |
| **Pricing & Free Tier** | **ACA Free Grant**: 180k vCPU-s + 360k GiB-s + 2M req/mo free.<br/>Files + Blob: **<$0.50/mo**. | **ACA Free Grant**: 180k vCPU-s + 360k GiB-s + 2M req/mo free.<br/>Files: **<$0.30/mo**. | **F1**: Free (60 CPU-min/day, sleeps, no custom SSL).<br/>**B1**: ~$13/mo (AlwaysOn, custom SSL). |
| **Zero Data Loss on Restart** | **100% Guaranteed**: SQLite transactions commit synchronously to Azure Files. | **100% Guaranteed**: SQLite transactions commit synchronously to Azure Files. | **100% Guaranteed**: Data lives in persistent `/home` volume. |
| **SQLite Concurrency & Locking** | **Single Replica (`maxReplicas: 1`)**.<br/>`PRAGMA journal_mode = DELETE`. | **Single Replica (`maxReplicas: 1`)**.<br/>`PRAGMA journal_mode = DELETE`. | **Single Instance (`AlwaysOn = true`)**.<br/>`PRAGMA journal_mode = DELETE`. |
| **Custom Domain & SSL** | **100% Free Azure Managed Certificates** (`Microsoft.App/managedEnvironments/managedCertificates`) with auto-renewal. | **100% Free Azure Managed Certificates** with auto-renewal. | **Free Managed Cert on B1+**.<br/>F1 requires Cloudflare Free Proxy workaround. |
| **Security Posture** | Managed Identity, Azure Key Vault, TLS 1.3, internal/external ingress, DDoS basic. | Managed Identity, Azure Key Vault, TLS 1.3, internal/external ingress, DDoS basic. | Managed Identity, Key Vault references, HTTPS only, IP access restrictions. |
| **CI/CD Integration** | GitHub Actions / Azure DevOps (`azure/container-apps-deploy-action`). | GitHub Actions / Azure DevOps (`azure/container-apps-deploy-action`). | GitHub Actions / Azure DevOps (`azure/webapps-deploy`). |
| **Verdict** | **Best Practice Cloud-Native**: Separates transactional DB from bulk media; cheapest (<$0.50/mo), free managed TLS. | **Simplest Serverless**: Zero code changes to photo service; single share mount (<$0.30/mo), free managed TLS. | **Traditional PaaS**: Simple `/home` persistence, but F1 free tier lacks AlwaysOn & SSL; B1 costs ~$13/mo. |


---

## 2. The SQLite Cloud Persistence Doctrine (Zero Data Loss Rules)

To ensure SQLite never suffers data loss, silent corruption, or file-lock deadlocks in cloud environments, every deployment MUST adhere to these four golden rules:

### Rule 1: The Single-Replica & Single-Revision Constraint (`activeRevisionsMode: 'Single'`, `maxReplicas: 1`)
SQLite is an embedded, single-process write-locking database. In containerized environments, auto-scaling to 2 or more replicas or running concurrent multi-revision replicas pointing to the same shared SQLite file **will lead to database corruption or immediate `busy / locked` exceptions**.
- **In ACA**:
  - `activeRevisionsMode: 'Single'` in `infra/dev/app.bicep` configuration (ADR-120). Guarantees previous revision replicas are terminated before activating the new container revision, preventing mutual SMB CIFS file-handle sharing violations.
  - `maxReplicas: 1` (strict single-writer invariant across all environments).
  - `minReplicas`: Set to `1` across environments (or during active development) to prevent premature KEDA scale-to-zero deactivation during startup and health probe evaluation (ADR-118).
- In App Service: Scale out must be fixed at `1` instance.
- In VM: Only 1 application container running at any time.

### Rule 2: Local Ephemeral Active SQLite Cache & Storage Vault Sync (ADR-120)
- **The SMB CIFS Write Transaction Lock Issue**:
  - Azure Files SMB/CIFS network protocol does not support low-level POSIX advisory byte-range locking (`fcntl` / `lockf`) or memory-mapped file locking (`.shm`).
  - Standard SQLite write transactions (`SaveChangesAsync()` / `Commit()`) executed directly against an SMB mount time out after 30 seconds with `SQLite Error 5: database is locked`.
- **The Local Ephemeral Active Cache Pattern (ADR-120)**:
  - **Decoupled NVMe Execution**: Active database reads and writes execute against local container ephemeral NVMe storage (`/tmp/diet_dost.db`). SQLite runs in native **WAL mode** (`PRAGMA journal_mode = WAL`) with native POSIX byte-locking and sub-millisecond query execution (<1ms).
  - **Bi-directional Startup Hydration**: At boot, `StorageInfrastructureExtensions` copies `/app/data/diet_dost.db` down to `/tmp/diet_dost.db`. If missing, it creates and seeds it locally.
  - **Pristine Seed Flush**: On startup completion, `DatabaseInitializationExtensions` invokes `ISqliteStorageVaultSyncService.SyncActiveToVaultAsync()` to flush seeded data up to `/app/data/diet_dost.db`.
  - **Periodic & Graceful Vault Synchronization**: `SqliteStorageVaultSyncService` runs every 30 seconds to checkpoint active WAL pages (`PRAGMA wal_checkpoint(PASSIVE)`) and perform a safe file copy to `/app/data/diet_dost.db`. On container termination (`StopAsync` / SIGTERM), it performs a final graceful sync to ensure zero data loss.
- **Local SSD (VM)**: Native Linux ext4/xfs filesystem fully supports shared memory. Always enable WAL mode for maximum read concurrency:
  ```sql
  PRAGMA journal_mode = WAL;
  PRAGMA synchronous = NORMAL;
  PRAGMA busy_timeout = 5000;
  ```

### Rule 3: Unified Data Directory for Database and Photo Uploads
Diet-Dost stores both the database file (`diet_dost.db`) and user photos (`uploads/meals`, `uploads/progress`).
The persistent volume mount MUST cover both paths:
- Mount point in container: `/app/data`
- Connection String: `Data Source=/app/data/diet_dost.db` (private cache; `Cache=Shared` eliminated per ADR-117 to prevent table locking collisions).
- Photo Storage Path: `Storage:WebRootPath=/app/data/wwwroot` or symlinked `/app/data/uploads` -> `/app/wwwroot/uploads`.

### Rule 4: Automated Hot-Backup to Azure Blob Storage
Network file share or VM disk snapshot is not a substitute for database transaction-safe backups. An automated daily cron or background task must execute SQLite's online backup API:
```bash
sqlite3 /app/data/diet_dost.db ".backup '/app/data/backup_today.db'"
az storage blob upload --account-name <storage> --container-name db-backups --file /app/data/backup_today.db --name "diet_dost_$(date +%Y%m%d_%H%M%S).db"
```

---

## 3. Option 1: Azure Container Apps (ACA) + Azure Files (Recommended)

### 3.0 Automated Pre-Deployment Setup via PowerShell (`scripts/setup-azure-pre-deployment.ps1`)
Before triggering CI/CD pipelines, configure foundational Azure resources, Entra ID app registrations, federated OIDC credentials, and Key Vault using the automated PowerShell script:
- **Guide**: [`docs/AZURE_PRE_DEPLOYMENT_POWERSHELL_GUIDE.md`](file:///c:/Users/nikunj.banker/source/repos/diet-dost/docs/AZURE_PRE_DEPLOYMENT_POWERSHELL_GUIDE.md)
- **Script**: [`scripts/setup-azure-pre-deployment.ps1`](file:///c:/Users/nikunj.banker/source/repos/diet-dost/scripts/setup-azure-pre-deployment.ps1)
- **Zero Hardcoded Secrets Policy**:
  - The script dynamically resolves `$SubscriptionId`, `$TenantId`, and `$AppRegistrationId` via authenticated `az account show` and `az ad app list` queries.
  - No subscription IDs, tenant IDs, or client secrets are hardcoded in code or documentation.
  - Automatically provisions Azure Key Vault with `enablePurgeProtection: true` and 90-day soft-delete.
  - Establishes OIDC Federated Identity Credentials for GitHub Actions with immutable owner/repo IDs (`repo:nikunjbanker@3224683/diet-dost@1371432061:environment:<env>`) and classic fallback.

```powershell
# Execute pre-deployment setup locally (sole operator: @nikunjbanker)
pwsh -File scripts/setup-azure-pre-deployment.ps1
```

### 3.1 Architecture Overview
```mermaid
graph TD
    User([End User / Mobile Browser]) -->|Direct HTTPS / Port 443| Domain[Custom Domain: dev.diet-dost.in<br/>Direct CNAME + TXT Verification]
    Domain -->|CNAME + TXT Verification| ACA_Ingress[ACA Managed Ingress (Envoy)<br/>Free Managed TLS 1.3 Certificate]
    
    subgraph VNet_Perimeter ["VNet Perimeter & Zero-Trust NSG (nsg-dietdost-dev)"]
        subgraph NSG_Rules ["NSG Stateful Firewall"]
            InRules["Inbound: 100 HTTPS, 110 AzureLoadBalancer, 120 VNet Internal, 4000 DENY ALL"]
            OutRules["Outbound: 100 SMB 445, 110 AzureCloud 443, 120 DNS 53, 130 NTP 123, 140 Gemini AI 443, 150 VNet Internal, 4000 DENY ALL"]
        end

        subgraph ACA_Perimeter ["Azure Container Apps Environment (cae-dietdost-dev)"]
            ACA_Ingress --> AppContainer[Diet-Dost WebGateway Container<br/>.NET 11 Runtime / Port 8080<br/>Replicas: min=1, max=1]
            
            AppContainer -.->|Assigned Managed Identity| MI[User-Assigned Identity<br/>id-dietdost-dev]
            MI -.->|Role: AcrPull (7f951dda...)| ACR[Azure Container Registry<br/>crdietdost* (Admin Disabled)]
            ACR -->|Secure OCI Image Pull via Port 443| AppContainer
            MI -.->|Role: Key Vault Secrets User| KV[Azure Key Vault<br/>kvdietdost*]
            AppContainer -.->|Secret Resolution| KV
            AppContainer -.->|OTLP Telemetry| AppInsights[Azure Log Analytics / Monitor]
        end
    end
    
    subgraph Azure_Storage ["Azure Storage Account (stgdietdost*)"]
        AppContainer -->|Volume Mount: /app/data (AES-GCM)| FileShare[Azure Files SMB Share<br/>dietdost-data<br/>- diet_dost.db<br/>- uploads/]
    end
```

### 3.2 Azure Resource Provisioning Script (Azure CLI)
Run these commands in PowerShell or Bash with Azure CLI (`az login`):

```bash
# 1. Variables
RESOURCE_GROUP="rg-dietdost-prod"
LOCATION="centralindia" # Or eastus, westeurope, etc.
STORAGE_ACCOUNT="stgdietdost$RANDOM"
SHARE_NAME="dietdost-data"
ACR_NAME="crdietdost$RANDOM"
ENV_NAME="cae-dietdost-prod"
APP_NAME="app-dietdost-web"

# 2. Create Resource Group
az group create --name $RESOURCE_GROUP --location $LOCATION

# 3. Create Storage Account (Standard LRS is ultra low-cost ~$0.05/GB/mo)
az storage account create \
  --name $STORAGE_ACCOUNT \
  --resource-group $RESOURCE_GROUP \
  --location $LOCATION \
  --sku Standard_LRS \
  --kind StorageV2 \
  --enable-large-file-share false

# Retrieve Storage Key
STORAGE_KEY=$(az storage account keys list --resource-group $RESOURCE_GROUP --account-name $STORAGE_ACCOUNT --query "[0].value" --output tsv)

# 4. Create File Share
az storage share-rm create \
  --resource-group $RESOURCE_GROUP \
  --storage-account $STORAGE_ACCOUNT \
  --name $SHARE_NAME \
  --quota 10

# 5. Create Azure Container Registry (Basic SKU)
az acr create \
  --resource-group $RESOURCE_GROUP \
  --name $ACR_NAME \
  --sku Basic \
  --admin-enabled true

# 6. Create Log Analytics Workspace
WORKSPACE_NAME="log-dietdost-prod"
az monitor log-analytics workspace create \
  --resource-group $RESOURCE_GROUP \
  --workspace-name $WORKSPACE_NAME \
  --location $LOCATION

WORKSPACE_ID=$(az monitor log-analytics workspace show --resource-group $RESOURCE_GROUP --workspace-name $WORKSPACE_NAME --query customerId --output tsv)
WORKSPACE_KEY=$(az monitor log-analytics workspace get-shared-keys --resource-group $RESOURCE_GROUP --workspace-name $WORKSPACE_NAME --query primarySharedKey --output tsv)

# 7. Create Azure Container Apps Environment
az containerapp env create \
  --name $ENV_NAME \
  --resource-group $RESOURCE_GROUP \
  --location $LOCATION \
  --logs-workspace-id $WORKSPACE_ID \
  --logs-workspace-key $WORKSPACE_KEY

# 8. Link Azure File Share to ACA Environment as a Durable Storage Volume
az containerapp env storage set \
  --name $ENV_NAME \
  --resource-group $RESOURCE_GROUP \
  --storage-name dietdoststorage \
  --azure-file-account-name $STORAGE_ACCOUNT \
  --azure-file-account-key $STORAGE_KEY \
  --azure-file-share-name $SHARE_NAME \
  --access-mode ReadWrite
```

### 3.3 Production Containerfile (Multi-Stage .NET 11)
Save as `Containerfile` or `Dockerfile` at repository root:

```dockerfile
# Build Stage
FROM mcr.microsoft.com/dotnet/sdk:11.0-preview AS build
WORKDIR /src

# Copy project files for caching restore layer
COPY src/Nutrition.Domain/*.csproj src/Nutrition.Domain/
COPY src/Nutrition.Application/*.csproj src/Nutrition.Application/
COPY src/Nutrition.Infrastructure/*.csproj src/Nutrition.Infrastructure/
COPY src/Nutrition.ServiceDefaults/*.csproj src/Nutrition.ServiceDefaults/
COPY src/Nutrition.WebGateway/*.csproj src/Nutrition.WebGateway/

RUN dotnet restore src/Nutrition.WebGateway/Nutrition.WebGateway.csproj

# Copy full source and publish
COPY . .
RUN dotnet publish src/Nutrition.WebGateway/Nutrition.WebGateway.csproj \
    -c Release \
    -o /app/publish \
    --no-restore

# Runtime Stage
FROM mcr.microsoft.com/dotnet/aspnet:11.0-preview AS runtime
WORKDIR /app

# Ensure data directory exists for volume mount
RUN mkdir -p /app/data /app/wwwroot/uploads

COPY --from=build /app/publish .

# Environment Defaults for Container Apps
ENV ASPNETCORE_URLS=http://+:8080
ENV ASPNETCORE_ENVIRONMENT=Production
ENV Database__Provider=Sqlite
ENV ConnectionStrings__DefaultConnection="Data Source=/app/data/diet_dost.db;Cache=Shared"
ENV Storage__WebRootPath="/app/data/wwwroot"

EXPOSE 8080

ENTRYPOINT ["dotnet", "Nutrition.WebGateway.dll"]
```

### 3.4 Deploy Container App with Mounted Volume
```bash
ACR_SERVER="${ACR_NAME}.azurecr.io"

# Initial deployment
az containerapp create \
  --name $APP_NAME \
  --resource-group $RESOURCE_GROUP \
  --environment $ENV_NAME \
  --image "${ACR_SERVER}/diet-dost-web:latest" \
  --target-port 8080 \
  --ingress external \
  --registry-server $ACR_SERVER \
  --registry-username $ACR_NAME \
  --registry-password $(az acr credential show --name $ACR_NAME --query "passwords[0].value" -o tsv) \
  --min-replicas 1 \
  --max-replicas 1 \
  --cpu 0.5 \
  --memory 1.0Gi \
  --volume-mount-path /app/data \
  --volume-name dietdoststorage
```

### 3.5 Zero-Trust Network & Security Infrastructure Baseline (Bicep IaC)
The foundation infrastructure in [`infra/<env>/infra.bicep`](file:///c:/Users/nikunj.banker/source/repos/diet-dost/infra/dev/infra.bicep) implements a defense-in-depth, Zero-Trust network boundary designed for dev-test free-tier containment ($0 incremental cost):
1. **Network Security Group (`nsg-dietdost-${environment}`)**:
   - Attached to ACA infrastructure subnet `snet-aca-infra` to comply with Checkov `CKV_AZURE_9`.
   - **Inbound Rules**: Allows HTTPS (443) and `AzureLoadBalancer` (satisfies Checkov `CKV_AZURE_160` by restricting HTTP port 80).
   - **Outbound Rules**: Allows Port 445 strictly to `Storage` service tag; Port 443 to `AzureCloud` and `Internet` (for Gemini AI APIs); Port 53 (DNS); and Port 123 (NTP).
2. **Azure Files SMB 3.1.1 Encryption & Soft-Delete**:
   - Configures SMB 3.1.1 protocol encryption (`AES-128-GCM` / `AES-256-GCM`) across `fileServices`.
   - Enforces Kerberos ticket authentication and disables legacy NTLMv1.
   - Enables 7-day share soft-delete retention to prevent accidental loss of `diet_dost.db`.
3. **Key Vault Audit Diagnostics & Metric Alerts**:
   - Streams `AuditEvent` and all metrics from Key Vault to Log Analytics (`diag-kv-${environment}`).
   - Deploys Azure Monitor Metric Alert (`alert-kv-unauthorized-${environment}`) triggering when Key Vault 401/403 responses exceed 5 in a 5-minute window (within free platform metric alerts quota).
4. **Ingress IP Security Restrictions**:
   - [`infra/<env>/app.bicep`](file:///c:/Users/nikunj.banker/source/repos/diet-dost/infra/dev/app.bicep) supports configurable `ipSecurityRestrictions` for exterior IP allowlisting.

---

## 4. Option 2: Azure App Service Linux (F1 Free / B1 Basic)

### 4.1 Architecture Overview
- Web App deployed on Linux App Service Plan.
- Persistent storage enabled via application setting:
  `WEBSITES_ENABLE_APP_SERVICE_STORAGE = true`
- All files in `/home` are preserved across restarts, crashes, and deployments.
- SQLite path: `/home/data/diet_dost.db`.

### 4.2 Trade-offs & Critical Gotchas
- **Free Tier (F1)**:
  - Pros: 100% free forever.
  - Cons:
    - 60 CPU-minutes per day quota (app stops responding when quota is exceeded).
    - No "Always On" setting (app sleeps after 20 minutes of inactivity; next request suffers a 15–30s cold start).
    - **No Free Managed SSL Certificate**: Azure does not issue free managed SSL certificates on F1. To use a custom domain securely on F1, you must route DNS through **Cloudflare Free Tier** (Cloudflare terminates SSL for free and proxies traffic to Azure HTTP).
- **Basic Tier (B1 - ~$13/month)**:
  - Pros: Dedicated CPU, 1.75 GB RAM, "Always On" supported, and **Free App Service Managed Certificates** included.
  - Cons: Incurs monthly subscription fee.

### 4.3 App Service Provisioning Script
```bash
APP_PLAN="asp-dietdost-prod"

# Create Plan (B1 for production custom domain + AlwaysOn, or F1 for testing)
az appservice plan create \
  --name $APP_PLAN \
  --resource-group $RESOURCE_GROUP \
  --is-linux \
  --sku B1

# Create Web App
az webapp create \
  --name "app-dietdost-service" \
  --resource-group $RESOURCE_GROUP \
  --plan $APP_PLAN \
  --deployment-container-image-name "${ACR_NAME}.azurecr.io/diet-dost-web:latest"

# Enable Persistent /home Storage
az webapp config appsettings set \
  --name "app-dietdost-service" \
  --resource-group $RESOURCE_GROUP \
  --settings \
    WEBSITES_ENABLE_APP_SERVICE_STORAGE=true \
    ConnectionStrings__DefaultConnection="Data Source=/home/data/diet_dost.db;Cache=Shared" \
    Storage__WebRootPath="/home/data/wwwroot" \
    ASPNETCORE_ENVIRONMENT=Production
```

---

## 5. Option 3: Azure B1s Virtual Machine (Docker + Nginx + Certbot)

### 5.1 Architecture Overview
- Virtual Machine: **Standard_B1s** (1 vCPU, 1 GB RAM).
- Azure provides Standard_B1s for **12 months free** (750 hours/month) for new Azure accounts, along with 2x 64 GB P6 Managed SSD disks.
- SQLite sits on a **local ext4 SSD** partition.
- **Why it is technically superior for SQLite**: Local block storage supports native POSIX shared memory (`mmap`). This allows full **SQLite WAL mode (`journal_mode=WAL`)**, providing the lowest latency and highest concurrency.

### 5.2 VM Provisioning & Setup Script
```bash
VM_NAME="vm-dietdost-prod"

# 1. Create VM with Ubuntu 24.04 LTS (B1s SKU)
az vm create \
  --resource-group $RESOURCE_GROUP \
  --name $VM_NAME \
  --image Ubuntu2404 \
  --size Standard_B1s \
  --admin-username azureuser \
  --generate-ssh-keys \
  --public-ip-sku Standard

# 2. Open HTTP and HTTPS ports in Network Security Group (NSG)
az vm open-port --resource-group $RESOURCE_GROUP --name $VM_NAME --port 80 --priority 1000
az vm open-port --resource-group $RESOURCE_GROUP --name $VM_NAME --port 443 --priority 1001

# 3. Retrieve Public IP
VM_IP=$(az vm show -d -g $RESOURCE_GROUP -n $VM_NAME --query publicIps -o tsv)
echo "VM Public IP: $VM_IP"
```

### 5.3 On-Host Docker Compose & Nginx Configuration (`docker-compose.yml`)
SSH into the VM (`ssh azureuser@$VM_IP`) and deploy:

```yaml
version: '3.8'

services:
  dietdost-app:
    image: crdietdost.azurecr.io/diet-dost-web:latest
    restart: always
    environment:
      - ASPNETCORE_ENVIRONMENT=Production
      - ASPNETCORE_URLS=http://+:8080
      - ConnectionStrings__DefaultConnection=Data Source=/app/data/diet_dost.db;Cache=Shared
      - Storage__WebRootPath=/app/data/wwwroot
    volumes:
      - /var/lib/dietdost/data:/app/data
    networks:
      - webnet

  nginx:
    image: nginx:alpine
    restart: always
    ports:
      - "80:80"
      - "443:443"
    volumes:
      - ./nginx.conf:/etc/nginx/nginx.conf:ro
      - ./certbot/conf:/etc/letsencrypt:ro
      - ./certbot/www:/var/www/certbot:ro
    depends_on:
      - dietdost-app
    networks:
      - webnet

  certbot:
    image: certbot/certbot
    restart: unless-stopped
    volumes:
      - ./certbot/conf:/etc/letsencrypt
      - ./certbot/www:/var/www/certbot
    entrypoint: "/bin/sh -c 'trap exit TERM; while :; do certbot renew; sleep 12h & wait $${!}; done;'"

networks:
  webnet:
    driver: bridge
```

---

## 6. Custom Domain & Managed TLS DNS Verification Walkthrough

To bind your custom domain (e.g. `dev.diet-dost.in`) to Azure Container Apps with a free managed SSL certificate:

### Step 6.1: Retrieve Ingress FQDN and Verification ID
```bash
# Get the ACA Default Domain FQDN
ACA_FQDN=$(az containerapp show --name $APP_NAME --resource-group $RESOURCE_GROUP --query "properties.configuration.ingress.fqdn" -o tsv)

# Get the Environment Domain Verification Code
CUSTOM_DOMAIN_VERIFICATION_ID=$(az containerapp env show --name $ENV_NAME --resource-group $RESOURCE_GROUP --query "properties.customDomainConfiguration.customDomainVerificationId" -o tsv)

echo "ACA Target FQDN: $ACA_FQDN"
echo "Verification ID: $CUSTOM_DOMAIN_VERIFICATION_ID"
```

### Step 6.2: Configure DNS Records at Domain Registrar (GoDaddy, Namecheap, Cloudflare, etc.)
Add two DNS records for your subdomain (e.g. `dev`):

| Record Type | Host / Name | Value / Destination | TTL | Purpose |
| :--- | :--- | :--- | :--- | :--- |
| **CNAME** | `dev` | `$ACA_FQDN` (e.g. `app-dietdost-web.happyrock-1234.centralindia.azurecontainerapps.io`) | 300 | Routes web traffic |
| **TXT** | `asuid.dev` | `$CUSTOM_DOMAIN_VERIFICATION_ID` | 300 | Proves domain ownership to Azure |

> [!NOTE]
> If configuring the apex/root domain (e.g. `diet-dost.in`), create an `A` record pointing to the ACA Environment Static IP (`properties.staticIp`) and a `TXT` record named `asuid` with `$CUSTOM_DOMAIN_VERIFICATION_ID`.

### Step 6.3: Bind Domain & Issue Free Azure Managed Certificate
Once DNS propagates (usually 1–5 minutes):

```bash
DOMAIN_NAME="dev.diet-dost.in"

# 1. Add hostname to Container App
az containerapp hostname add \
  --name $APP_NAME \
  --resource-group $RESOURCE_GROUP \
  --hostname $DOMAIN_NAME

# 2. Provision Free Azure Managed Certificate & Bind
az containerapp hostname bind \
  --name $APP_NAME \
  --resource-group $RESOURCE_GROUP \
  --hostname $DOMAIN_NAME \
  --environment $ENV_NAME \
  --validation-method CNAME
```
Azure Container Apps handles automatic 90-day renewal with zero maintenance.

---

## 7. Automated Aspire CI/CD Pipeline Architecture (GitHub Actions)

Diet-Dost implements the authoritative **.NET Aspire Cloud Deployment Pipeline** ([aspire.dev/deployment/deploy-with-aspire/](https://aspire.dev/deployment/deploy-with-aspire/)) decomposed into two specialized on-demand workflows:

```mermaid
graph TD
    subgraph Aspire_AppHost ["Aspire AppHost Application Model (src/Nutrition.AppHost)"]
        Builder[builder.AddAzureContainerAppEnvironment]
        Storage[builder.AddAzureStorage]
        Web[webGateway.PublishAsAzureContainerApp]
    end

    subgraph Workflow_Infra ["Pipeline 1: Aspire - Provision Azure Infrastructure (.github/workflows/azure-infra-deploy.yml)"]
        InfraEval[aspire publish --apphost src/Nutrition.AppHost]
        InfraBicep[ARM Deploy: infra/<env>/infra.bicep]
        InfraOut[Output: CAE Environment, SMB Share, Static IP, Custom Domain ID]
        InfraEval --> InfraBicep --> InfraOut
    end

    subgraph Workflow_App ["Pipeline 2: Aspire - Build & Deploy Application (.github/workflows/azure-app-deploy.yml)"]
        SecurityGate[OWASP NuGet Audit & 100% Test Pass]
        AppEval[aspire publish --apphost src/Nutrition.AppHost]
        OCIBuild[Podman Build & Trivy Image Scan]
        ACRPush[Podman Push to ACR]
        AutoInfra[Ensure / Provision Foundation: infra/<env>/infra.bicep]
        AppBicep[ARM Deploy: infra/<env>/app.bicep]
        Verify[Health & Revision FQDN Verification]
        SecurityGate --> AppEval --> OCIBuild --> ACRPush --> AutoInfra --> AppBicep --> Verify
    end

    Aspire_AppHost -.-> Workflow_Infra
    Aspire_AppHost -.-> Workflow_App
```

### 7.1 Pipeline 1: Infrastructure Provisioning (`.github/workflows/azure-infra-deploy.yml`)
- **Purpose**: Provisions / updates foundational cloud infrastructure without touching the application workload via a three-stage enterprise deployment process.
- **Trigger**: Strictly on-demand (`workflow_dispatch`).
- **Sequential Stages**:
  1. **Stage 1: Validate (`validate-infrastructure`)**:
     - Evaluates Aspire AppHost model (`aspire publish --apphost src/Nutrition.AppHost`) and generates infrastructure manifests.
     - Runs Pre-Deployment Gitleaks secret scan.
     - Compiles and lints Bicep templates (`az bicep build --file infra/${{ inputs.environment }}/infra.bicep`).
     - Authenticates via passwordless GitHub Actions OIDC (`azure/login@v2`).
     - Pre-flight verifies/creates target Resource Group.
     - Runs Step 8b: Detects and auto-recovers soft-deleted Key Vaults scoped to target environment (`kvdost${{ inputs.environment }}*`, ADR-102 & ADR-108) to prevent ARM `ConflictError` idempotency blocks while ignoring legacy vaults.
     - Executes live Azure Resource Manager pre-flight validation (`az deployment group validate`) ensuring schema and quota compliance (supporting optional `keyVaultName`).
     - Emits Stage 1 Validation Summary to `$GITHUB_STEP_SUMMARY`.
  2. **Stage 2: Preview (`preview-infrastructure`)**:
     - Authenticates to Azure CLI via OIDC.
     - Executes Azure ARM What-If analysis (`az deployment group what-if --result-format ResourceIdOnly`).
     - Publishes formatted preview change matrix (Create, Modify, Delete, NoChange) directly to `$GITHUB_STEP_SUMMARY` for operator visibility before mutation.
  3. **Stage 3: Provision (`provision-infrastructure`)**:
     - Runs Step 3b: Target environment Key Vault soft-delete auto-recovery guard pass (`kvdost${environment}*`).
     - Deploys [`infra/<env>/infra.bicep`](file:///c:/Users/nikunj.banker/source/repos/diet-dost/infra/dev/infra.bicep) via `Azure/arm-deploy@v2` (VNet, Subnet, NSG, Storage Account with SMB share `dietdost-data-${environment}`, Log Analytics, workspace-based Application Insights `appi-dietdost-${environment}` with `DisableLocalAuth: true`, ACA Environment, durable storage link `dietdoststorage`, Key Vault, and User-Assigned Managed Identity with `AcrPull`, `Key Vault Secrets User`, and `Monitoring Metrics Publisher` roles).
     - Emits and verifies infrastructure connection details (ACA Environment Name, SMB File Share, Static IP, Custom Domain Verification ID, ACR Name, Key Vault URI).
     - Publishes Stage 3 Completion Summary table to `$GITHUB_STEP_SUMMARY`.

### 7.2 Pipeline 2: Application Build & Deployment (`.github/workflows/azure-app-deploy.yml`)
- **Purpose**: Builds, tests, scans, and deploys the Diet-Dost application container revision with persistent SQLite SMB volume mount.
- **Trigger**: Strictly on-demand (`workflow_dispatch`).
- **Automatic Infrastructure Guarantee**: Includes `provisionInfra: true` (default `true`) which automatically verifies and provisions the foundation infrastructure (`infra/${{ inputs.environment }}/infra.bicep`) before deploying the application workload (`infra/${{ inputs.environment }}/app.bicep`).
- **Pre-Deployment Security Gates & Execution Sequence**:
  1. **OWASP A06 Dependency Audit**: Scans all NuGet packages for known CVEs via `dotnet list package --vulnerable --include-transitive`.
  2. **Stage 1 Fail-Fast Base Image Scan (Trivy)**: Scans runtime base image (`mcr.microsoft.com/dotnet/aspnet:11.0`, <15s) to fail fast before touching Azure resources (ADR-108).
  3. **100% Pass Test Standard**: Runs all unit, domain, and security test suites via `dotnet test --configuration Release`.
  4. **Aspire Application Model Validation**: Runs `aspire publish` to evaluate AppHost configuration.
  5. **Deterministic Key Vault Resolution**: Resolves Key Vault strictly filtered by target environment (`kvdost${{ inputs.environment }}*`), preventing legacy vault selection.
  6. **Firewall ACL Secret Synchronization**: Whitelists runner IP using `--name "$KV_NAME"` with 10-second propagation guard, seeds application secrets, and prunes firewall rule.
  7. **Podman Container Image Build**: Compiles OCI image via root `Containerfile` (patched .NET 11 runtime).
  8. **Trivy Container Security Gate**: Scans built image for CRITICAL vulnerabilities before push.
  9. **Podman Push to ACR**: Authenticates and pushes versioned and `latest` tags.
  10. **Deploy Workload Revision**: Deploys [`infra/<env>/app.bicep`](file:///c:/Users/nikunj.banker/source/repos/diet-dost/infra/dev/app.bicep) binding `/app/data` to `dietdoststorage`, enforcing `minReplicas: 1, maxReplicas: 1`, and injecting `APPLICATIONINSIGHTS_CONNECTION_STRING` (scoped strictly to application logs/exceptions via `DefaultAzureCredential`). Workload deploys decoupled from managed certificate to avoid ARM circular dependencies (ADR-109).
  11. **Post-Deployment Verification**: Asserts container revision health and queries active default Azure Ingress FQDN.
  12. **Resilient Custom Domain & Managed TLS (Step 11b)**: When `enableCustomDomain: true`, checks public DNS for CNAME resolution. If verified, calls `az containerapp hostname add` and `hostname bind` to provision free Managed Certificate with SNI; if DNS has not yet propagated, emits registrar CNAME/TXT instructions to `$GITHUB_STEP_SUMMARY` without failing the deployment.

### Azure SQL SKU Cost Guardrail
- Azure SQL deployments must use the Basic DTU service objective (`Basic`, 5 DTUs) with a 2 GB maximum database size in `infra/<env>/sql.bicep`.
- Do not configure General Purpose Serverless SKUs, vCore capacity, auto-pause, or free-limit exhaustion properties for the deployed SQL database.
- The application and infrastructure workflows must identify the Basic DTU tier in their summaries. Bicep applies this SKU to existing databases on the next deployment; operators must back up the database and verify the 2 GB limit before deploying.

### Azure DocumentDB (Free Tier) IaC & CI/CD Governance (ADR-177, ADR-179, ADR-180, ADR-181)
- **Bicep Resource**: `infra/<env>/documentdb.bicep` provisions `Microsoft.DocumentDB/mongoClusters@2024-07-01` with `tier: 'Free'`, `serverVersion: '6.0'`, `storage.sizeGb = 32`, `sharding.shardCount = 1`, and `highAvailability.targetMode = 'Disabled'`.
- **ARM 2024-07-01 Schema Compliance (ADR-181)**: ARM schema mandates `sharding` and `highAvailability` blocks for `mongoClusters`. Single-node Lifetime Free Tier clusters configure `shardCount: 1` and `targetMode: 'Disabled'`.
- **Architectural Distinction**: Strictly Azure DocumentDB (Mongo vCore Free Tier) and **NOT** Azure Cosmos DB for MongoDB. Offers dedicated vCore architecture, zero RU limits, and zero RU throttling.
- **Zero-Trust Network Perimeter (ADR-180)**:
  - Azure Container Apps Connectivity: `infra.bicep` sets `allowAllAzureServices: true` on `documentdb.bicep`, deploying the Azure-internal `AllowAzureServices` (`0.0.0.0` - `0.0.0.0`) firewall rule to permit ACA container app egress on port 27017, while blocking all non-Azure internet traffic.
  - Subnet Service Endpoints: Subnet declares `Microsoft.Sql` for Azure SQL, and strictly excludes `Microsoft.AzureCosmosDB` (DocumentDB vCore does not use VNet service endpoints, securing traffic via Azure Services firewall rules and Private Link).
  - Strict Port Segregation: Azure SQL (Port 1433 + 11000-11999) vs DocumentDB (Port 27017 + 10255) with zero port collisions.
- **Sole-Authority Secret Storage**: Connection strings are stored directly into Key Vault as secret `documentdb-connection-string`. Zero plaintext passwords or connection strings are emitted in Bicep outputs.
- **Workflow Parameters**:
  - `azure-infra-deploy.yml`: inputs `deployDocumentDb` (boolean) and `documentDbAdminLogin` (string).
  - `azure-app-deploy.yml`: input `databaseProvider` supports `DocumentDb`, auto-wiring Key Vault reference `ConnectionStrings__DocumentDbConnection`.

---

## 8. Verification & Operational Health Check

After deployment, perform these mandatory operational checks:
1. **Durable Restart Test**:
   - Log in and log a meal via `POST /api/meals/analyze-text`.
   - Restart the Container App: `az containerapp restart --name app-dietdost-web --resource-group rg-dietdost-prod`.
   - Refresh the food diary: verify all meals and nutritional ledgers are 100% intact.
2. **TLS 1.3 & SSL Verification**:
   - Access `https://dev.diet-dost.in`.
   - Check SSL certificate status: Issued by Microsoft Azure Managed Certificate authority with valid expiry.
3. **Application Logs**:
   - Stream live logs: `az containerapp logs show --name app-dietdost-web --resource-group rg-dietdost-prod --follow`.
   - Verify `SQLite database schema verified and initialized successfully with 0 errors.` appears on startup.

---

## 9. Environment Variables & Secrets Sole-Authority Protocol (@nikunjbanker Only)

Per Section 2 Rule 17 of `AGENTS.md` and ADR-078:
- **Sole Permitted Operator**: Strictly and exclusively `@nikunjbanker`.
- **Zero-Unilateral Creation / Modification**: AI agents, external contributors, and automated jobs must NEVER create, update, or delete environment variables or secrets (`gh secret`, `gh variable`, `az keyvault secret`) without explicit instruction from or execution by `@nikunjbanker`.
- **Encrypted Secret Enforcement**: Sensitive values (`JWT_KEY`, `GEMINI_API_KEY`, `SUPER_ADMIN_EMAIL`, `REQUIRE_MOBILE_VERIFICATION`) must reside strictly in GitHub encrypted secrets and Azure Key Vault, never as plaintext environment variables.
- **Workflow Gating**: Deployment workflows (`azure-app-deploy.yml`, `azure-infra-deploy.yml`) enforce `github.actor == 'nikunjbanker'` at job and step levels.

---

## 10. Living ADR Synchronization & Governance

Whenever making architectural, deployment, or infrastructure changes:
1. Record a dedicated atomic fragment in `docs/adr/devops/ADR-<YYYYMMDD>-<NNN>-<slug>.md`.
2. Execute automated manifest synchronization:
   ```powershell
   pwsh -File scripts/sync-adr-index.ps1
   ```
3. Verify `docs/adr/index.json` and `docs/adr/README.md` are updated with 0 errors.

---

## 11. Hardened Zero-Cost Deployment Profiles (ADR-195)

To eliminate fixed Load Balancer (`capp-svc-lb`), Static Public IPv4 (`capp-svc-lb-ip`), ACR Basic, and 24/7 idle ACA charges while maintaining 100% backward compatibility with `aca-standard`, `AzureSql`, and `Sqlite`:

| Profile (`hostingTarget`) | Network / LB / Static IP | Image Registry | Compute & Scale | Storage (`/app/data`) | Custom Domain & TLS |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **`aca-free` (Default)** | No VNet (₹0 LB / ₹0 Static IP) | Public `ghcr.io` (`@sha256:` digest + provenance attestation) | Consumption, `minReplicas: 0`, `maxReplicas: 1`, `0.5 vCPU / 1.0Gi` | Azure Files `SMB3.1.1` (`AES-128/256-GCM`), ~31 MB | Hostinger direct Managed TLS 1.3 (or Cloudflare Free + 15-yr Origin CA + `ipSecurityRestrictions`) |
| **`appservice-free` (Backup)** | No VNet (`infra/<env>/appservice.bicep`) | Public `ghcr.io` (`@sha256:` digest) | Linux `F1` Free (`60 CPU-min/day`, `1 GB RAM`, no Managed Identity) | Persistent `/home` (1 GB free) | Cloudflare Free Proxy + `SSL: Full (Strict)` + Origin Rule + `X-Origin-Verify` |
| **`aca-standard` (Legacy)** | VNet `snet-aca-infra` + NSG (paid LB/IP) | ACR Basic (`AcrPull` MI) | Consumption `minReplicas: 1` | Azure Files `SMB3.1.1` (`defaultAction: Deny`) | Native Managed TLS 1.3 |

### Zero-Cost Security Guardrails
1. **Explicit SMB 3.1.1 Encryption**: `infra/<env>/infra.bicep` configures `versions: 'SMB3.1.1'`, `channelEncryption: 'AES-128-GCM;AES-256-GCM'`, `kerberosTicketEncryption: 'AES-256'`, `authenticationMethods: 'NTLMv2;Kerberos'`.
2. **Non-Root Public Container**: `Containerfile` runs as `USER $APP_UID` (`1654`), omits `chmod -R 777`, and strips `appsettings.Development.json`.
3. **Fail-Closed Secrets & Digest Pinning**: `azure-app-deploy.yml` requires `JWT_KEY`, `SUPER_ADMIN_EMAIL`, and `SUPER_ADMIN_PASSWORD` secrets (zero hardcoded fallbacks), deploys immutable `@sha256:` digests, pins Trivy `0.75.0` with SHA-256 checksums, and attaches `actions/attest-build-provenance`.
4. **Data Protection & Key Vault Hardening**: `softDeleteRetentionInDays: 90`, `ProtectKeysWithAzureKeyVault` via `Key Vault Crypto User` role, `alert-kv-secret-changes-${environment}`, Log Analytics `dailyQuotaGb: 0.15`, and optional monthly `Microsoft.Consumption/budgets` alert.
5. **Tier-Aware 90-Day Photo Retention**: `PhotoRetentionCleanupService` purges `/uploads/users/{userId}/*` older than `PhotoRetentionDays` (`90` for `Free`/`Basic`, `-1` unlimited for `Premium`/`SuperAdmin`) + `7`-day grace period (`DryRun = true` initially, max `100` files/run, owner-scoped path + reparse-point check). `DeletePhotoAsync` preserves zero-physical-delete semantics for single-item soft deletes.
