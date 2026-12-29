// ==============================================================================
// Copyright (c) 2026 diet-dost and/or its contributors.
// Licensed under the "GNU Affero General Public License v3.0 only" and
// the "Server Side Public License, v 1"; you may not use this file except
// in compliance with, at your election, the "GNU Affero General Public
// License v3.0 only" or the "Server Side Public License, v 1".
// ==============================================================================
// Diet-Dost Application Deployment as Code (Bicep) - Workload Layer
// Target: Azure Container Apps Revision + SMB Persistent Volume Mount (/app/data)
// Pipeline: .github/workflows/azure-app-deploy.yml (Aspire Application Pipeline)
// ==============================================================================

@description('Target environment name (e.g. dev, prod).')
param environment string = 'dev'

@description('Azure region for the container app.')
param location string = resourceGroup().location

@description('Name of the Container App.')
param appName string = 'app-dietdost-web-${environment}'

@description('Resource ID of the ACA Managed Environment.')
param acaEnvironmentId string

@description('Container image reference (e.g. <registry>.azurecr.io/diet-dost-web:latest).')
param containerImage string

@description('Custom domain name to bind (e.g. dev.diet-dost.in).')
param customDomain string = '${environment}.diet-dost.in'

@description('Flag indicating whether custom domain binding should be applied.')
param enableCustomDomain bool = false

@description('Flag indicating whether 5-tier demo user accounts are enabled for showcase testing.')
param allowDemoUsers bool = true

@description('Optional list of IP security restrictions for Container App ingress (e.g. allowed CIDRs or WAF reverse proxies).')
param ipSecurityRestrictions array = []

@description('Name of the durable storage mount linked to the ACA environment.')
param storageMountName string = 'dietdoststorage'

@description('Optional Gemini API Key for AI nutrition feedback.')
@secure()
param geminiApiKey string = ''

@description('Azure Key Vault URI (e.g. https://<kv-name>.vault.azure.net/) for cloud secrets.')
param keyVaultUri string = ''

@description('Resource ID of User-Assigned Managed Identity for Key Vault authentication.')
param managedIdentityId string = ''

@description('Client ID of User-Assigned Managed Identity for Key Vault authentication.')
param managedIdentityClientId string = ''

@description('Optional cryptographic JWT signing key (fallback if Key Vault secret is not yet seeded).')
@secure()
param jwtKey string = ''

@description('Optional SuperAdmin email address (fallback if Key Vault secret is not yet seeded).')
param superAdminEmail string = ''

@description('Optional SuperAdmin password (fallback if Key Vault secret is not yet seeded).')
@secure()
param superAdminPassword string = ''

@description('Optional Azure Application Insights Connection String.')
@secure()
param appInsightsConnectionString string = ''

@description('Optional pre-provisioned certificate Resource ID (for custom domain binding or Cloudflare Origin CA cert).')
param certificateId string = ''

@description('Minimum number of replicas for Container App (0 enables consumption scale-to-zero to utilize Azure free tier grant).')
param minReplicas int = 0

@description('Maximum number of replicas for Container App (enforces single-writer invariant).')
param maxReplicas int = 1

@description('CPU allocation per replica (e.g. 0.5 for OOM safety above 435 MB peak, or 0.25 for 2x free-grant hours).')
param cpu string = '0.5'

@description('Memory allocation per replica (e.g. 1.0Gi or 0.5Gi).')
param memory string = '1.0Gi'

@description('Mount the durable Azure Files SMB volume at /app/data.')
param enableStorageMount bool = true

@description('Storage web root path used when enableStorageMount is true.')
param storageWebRootPath string = '/app/data/wwwroot'

@description('Attach Managed Identity registry auth (true for private ACR; false for public GHCR).')
param enableRegistryAuth bool = false

@description('Optional Azure Key Vault RSA key URI for encrypting ASP.NET Core Data Protection key ring.')
param dataProtectionKeyVaultKeyUri string = ''

@description('Optional comma-separated trusted proxy CIDRs (e.g. Cloudflare IP ranges) for ForwardedHeadersOptions.')
param trustedProxyCidrs string = ''

@description('Optional shared origin-verify secret injected by edge proxy (X-Origin-Verify).')
@secure()
param originVerifySecret string = ''

@description('Enable tier-aware 90-day photo retention cleanup for tiers below Premium.')
param photoRetentionEnabled bool = true

@description('Run photo retention cleanup in dry-run audit mode (recommended true for initial 7 days).')
param photoRetentionDryRun bool = true

@description('Grace period in days after photo expiration before physical deletion.')
param photoRetentionGraceDays int = 7

@description('Database persistence provider (Sqlite, AzureSql, SqlServer, DocumentDb).')
param databaseProvider string = 'DocumentDb'

@description('Optional Azure SQL Connection String (for Managed Identity or SQL auth).')
@secure()
param azureSqlConnectionString string = ''

@description('Optional Azure DocumentDB Connection String (for MongoDB auth).')
@secure()
param documentDbConnectionString string = ''

// ------------------------------------------------------------------------------
// Container App (Web Gateway & Mobile BFF Workload)
// ------------------------------------------------------------------------------
resource containerApp 'Microsoft.App/containerApps@2024-03-01' = {
  name: appName
  location: location
  identity: !empty(managedIdentityId) ? {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${managedIdentityId}': {}
    }
  } : {
    type: 'None'
  }
  properties: {
    managedEnvironmentId: acaEnvironmentId
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: {
        external: true
        targetPort: 8080
        transport: 'auto'
        allowInsecure: false
        ipSecurityRestrictions: !empty(ipSecurityRestrictions) ? ipSecurityRestrictions : null
        customDomains: (enableCustomDomain && !empty(certificateId)) ? [
          {
            name: customDomain
            bindingType: 'SniEnabled'
            certificateId: certificateId
          }
        ] : []
      }
      registries: (!empty(managedIdentityId) && enableRegistryAuth) ? [
        {
          server: split(containerImage, '/')[0]
          identity: managedIdentityId
        }
      ] : []
      secrets: !empty(keyVaultUri) && !empty(managedIdentityId) ? concat([
        {
          name: 'gemini-api-key'
          keyVaultUrl: '${keyVaultUri}secrets/gemini-api-key'
          identity: managedIdentityId
        }
        {
          name: 'jwt-key'
          keyVaultUrl: '${keyVaultUri}secrets/jwt-key'
          identity: managedIdentityId
        }
        {
          name: 'superadmin-password'
          keyVaultUrl: '${keyVaultUri}secrets/superadmin-password'
          identity: managedIdentityId
        }
        {
          name: 'app-insights-connection-string'
          keyVaultUrl: '${keyVaultUri}secrets/app-insights-connection-string'
          identity: managedIdentityId
        }
      ], databaseProvider == 'AzureSql' ? [
        {
          name: 'azure-sql-connection-string'
          keyVaultUrl: '${keyVaultUri}secrets/azure-sql-connection-string'
          identity: managedIdentityId
        }
      ] : (databaseProvider == 'DocumentDb' ? [
        {
          name: 'documentdb-connection-string'
          keyVaultUrl: '${keyVaultUri}secrets/documentdb-connection-string'
          identity: managedIdentityId
        }
      ] : (!empty(azureSqlConnectionString) ? [
        {
          name: 'azure-sql-connection-string'
          value: azureSqlConnectionString
        }
      ] : (!empty(documentDbConnectionString) ? [
        {
          name: 'documentdb-connection-string'
          value: documentDbConnectionString
        }
      ] : []))), !empty(originVerifySecret) ? [
        {
          name: 'origin-verify-secret'
          value: originVerifySecret
        }
      ] : []) : union(
        !empty(geminiApiKey) ? [
          {
            name: 'gemini-api-key'
            value: geminiApiKey
          }
        ] : [],
        !empty(jwtKey) ? [
          {
            name: 'jwt-key'
            value: jwtKey
          }
        ] : [],
        !empty(superAdminPassword) ? [
          {
            name: 'superadmin-password'
            value: superAdminPassword
          }
        ] : [],
        !empty(appInsightsConnectionString) ? [
          {
            name: 'app-insights-connection-string'
            value: appInsightsConnectionString
          }
        ] : [],
        !empty(azureSqlConnectionString) ? [
          {
            name: 'azure-sql-connection-string'
            value: azureSqlConnectionString
          }
        ] : [],
        !empty(documentDbConnectionString) ? [
          {
            name: 'documentdb-connection-string'
            value: documentDbConnectionString
          }
        ] : [],
        !empty(originVerifySecret) ? [
          {
            name: 'origin-verify-secret'
            value: originVerifySecret
          }
        ] : []
      )
    }
    template: {
      containers: [
        {
          name: 'diet-dost-web'
          image: containerImage
          resources: {
            cpu: json(cpu)
            memory: memory
          }
          env: [
            {
              name: 'ASPNETCORE_URLS'
              value: 'http://+:8080'
            }
            {
              name: 'ASPNETCORE_ENVIRONMENT'
              value: 'Production'
            }
            {
              name: 'ASPNETCORE_FORWARDEDHEADERS_ENABLED'
              value: 'true'
            }
            {
              name: 'OTEL_DOTNET_EXPERIMENTAL_OTLP_RETRY'
              value: 'in_memory'
            }
            {
              name: 'Database__Provider'
              value: databaseProvider
            }
            {
              name: 'Database__JournalMode'
              value: 'WAL'
            }
            {
              name: 'Database__UseEphemeralActiveCache'
              value: 'true'
            }
            {
              name: 'Database__StorageVaultPath'
              value: '/app/data/diet_dost.db'
            }
            {
              name: 'Database__ActiveDbPath'
              value: '/tmp/diet_dost.db'
            }
            {
              name: 'ConnectionStrings__DefaultConnection'
              value: 'Data Source=/app/data/diet_dost.db'
            }
            {
              name: 'ConnectionStrings__AzureSqlConnection'
              secretRef: databaseProvider == 'AzureSql' && ((!empty(keyVaultUri) && !empty(managedIdentityId)) || !empty(azureSqlConnectionString)) ? 'azure-sql-connection-string' : null
              value: databaseProvider != 'AzureSql' || ((empty(keyVaultUri) || empty(managedIdentityId)) && empty(azureSqlConnectionString)) ? '' : null
            }
            {
              name: 'ConnectionStrings__DocumentDbConnection'
              secretRef: databaseProvider == 'DocumentDb' && ((!empty(keyVaultUri) && !empty(managedIdentityId)) || !empty(documentDbConnectionString)) ? 'documentdb-connection-string' : null
              value: databaseProvider != 'DocumentDb' || ((empty(keyVaultUri) || empty(managedIdentityId)) && empty(documentDbConnectionString)) ? '' : null
            }
            {
              name: 'Storage__WebRootPath'
              value: enableStorageMount ? storageWebRootPath : ''
            }
            {
              name: 'Storage__PhotoRetention__Enabled'
              value: string(photoRetentionEnabled)
            }
            {
              name: 'Storage__PhotoRetention__DryRun'
              value: string(photoRetentionDryRun)
            }
            {
              name: 'Storage__PhotoRetention__GracePeriodDays'
              value: string(photoRetentionGraceDays)
            }
            {
              name: 'Security__AllowDemoUsers'
              value: string(allowDemoUsers)
            }
            {
              name: 'Security__OriginVerifySecret'
              secretRef: !empty(originVerifySecret) ? 'origin-verify-secret' : null
              value: empty(originVerifySecret) ? '' : null
            }
            {
              name: 'ForwardedHeaders__TrustedProxyCidrs'
              value: trustedProxyCidrs
            }
            {
              name: 'KeyVault__DataProtectionKeyUri'
              value: dataProtectionKeyVaultKeyUri
            }
            {
              name: 'AI__Google__ApiKey'
              secretRef: (!empty(keyVaultUri) && !empty(managedIdentityId)) || !empty(geminiApiKey) ? 'gemini-api-key' : null
              value: (empty(keyVaultUri) || empty(managedIdentityId)) && empty(geminiApiKey) ? '' : null
            }
            {
              name: 'Jwt__Key'
              secretRef: (!empty(keyVaultUri) && !empty(managedIdentityId)) || !empty(jwtKey) ? 'jwt-key' : null
              value: (empty(keyVaultUri) || empty(managedIdentityId)) && empty(jwtKey) ? '' : null
            }
            {
              name: 'Auth__SuperAdminEmail'
              value: superAdminEmail
            }
            {
              name: 'Auth__SuperAdminPassword'
              secretRef: (!empty(keyVaultUri) && !empty(managedIdentityId)) || !empty(superAdminPassword) ? 'superadmin-password' : null
              value: (empty(keyVaultUri) || empty(managedIdentityId)) && empty(superAdminPassword) ? '' : null
            }
            {
              name: 'KeyVault__VaultUri'
              value: keyVaultUri
            }
            {
              name: 'AZURE_CLIENT_ID'
              value: managedIdentityClientId
            }
            {
              name: 'APPLICATIONINSIGHTS_CONNECTION_STRING'
              secretRef: (!empty(keyVaultUri) && !empty(managedIdentityId)) || !empty(appInsightsConnectionString) ? 'app-insights-connection-string' : null
              value: (empty(keyVaultUri) || empty(managedIdentityId)) && empty(appInsightsConnectionString) ? '' : null
            }
          ]
          volumeMounts: enableStorageMount ? [
            {
              volumeName: storageMountName
              mountPath: '/app/data'
            }
          ] : []
          probes: [
            {
              type: 'Startup'
              httpGet: {
                path: '/healthz'
                port: 8080
              }
              initialDelaySeconds: 10
              periodSeconds: 5
              failureThreshold: 30
            }
            {
              type: 'Liveness'
              httpGet: {
                path: '/healthz'
                port: 8080
              }
              initialDelaySeconds: 30
              periodSeconds: 15
              failureThreshold: 5
            }
            {
              type: 'Readiness'
              httpGet: {
                path: '/ready'
                port: 8080
              }
              initialDelaySeconds: 20
              periodSeconds: 10
              timeoutSeconds: 10
              failureThreshold: 6
            }
          ]
        }
      ]
      scale: {
        minReplicas: minReplicas
        maxReplicas: maxReplicas // Single-writer invariant
        rules: [
          {
            name: 'http-scaling-rule'
            http: {
              metadata: {
                concurrentRequests: '10'
              }
            }
          }
        ]
      }
      volumes: enableStorageMount ? [
        {
          name: storageMountName
          storageType: 'AzureFile'
          storageName: storageMountName
        }
      ] : []
    }
  }
}

// ------------------------------------------------------------------------------
// Outputs
// ------------------------------------------------------------------------------
output appFqdn string = containerApp.properties.configuration.ingress.fqdn
output containerAppName string = containerApp.name
