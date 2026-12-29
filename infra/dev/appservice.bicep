// ==============================================================================
// Copyright (c) 2026 diet-dost and/or its contributors.
// Licensed under the "GNU Affero General Public License v3.0 only" and
// the "Server Side Public License, v 1"; you may not use this file except
// in compliance with, at your election, the "GNU Affero General Public
// License v3.0 only" or the "Server Side Public License, v 1".
// ==============================================================================
// Diet-Dost Optional Azure App Service Free (F1 Linux) Workload Module
// Used when hostingTarget == 'appservice-free' (backup zero-cost profile).
// Notes:
//   - F1 Free does NOT support native custom domains, managed TLS, or Managed Identity.
//   - Map dev.diet-dost.in via Cloudflare Free Proxy + SSL Full (Strict) + Origin Rule
//     (Host header rewrite -> <app>.azurewebsites.net) + Transform Rule (X-Origin-Verify).
//   - Hard limits: 60 CPU-min/day, 3 CPU-min/5-min burst, 1 GB RAM, 1 GB /home storage.
// ==============================================================================

@description('Target environment name (e.g. dev, prod).')
param environment string = 'dev'

@description('Azure region for the App Service Plan and Web App.')
param location string = resourceGroup().location

@description('Name of the App Service Plan.')
param planName string = 'asp-dietdost-free-${environment}'

@description('Name of the Linux Web App (must be globally unique under azurewebsites.net).')
param appName string = 'app-dietdost-web-${environment}'

@description('Container image reference (e.g. ghcr.io/nikunjbanker/diet-dost-web@sha256:...).')
param containerImage string

@description('Flag indicating whether 5-tier demo user accounts are enabled for showcase testing.')
param allowDemoUsers bool = true

@description('Database persistence provider (DocumentDb, AzureSql, Sqlite).')
param databaseProvider string = 'DocumentDb'

@description('DocumentDB connection string (encrypted at rest in App Service settings; F1 lacks Managed Identity).')
@secure()
param documentDbConnectionString string = ''

@description('Azure SQL connection string (optional, if databaseProvider == AzureSql).')
@secure()
param azureSqlConnectionString string = ''

@description('Google Gemini API Key for AI meal analysis.')
@secure()
param geminiApiKey string = ''

@description('Cryptographic JWT signing key (>= 32 bytes).')
@secure()
param jwtKey string = ''

@description('SuperAdmin email address.')
param superAdminEmail string = ''

@description('SuperAdmin password.')
@secure()
param superAdminPassword string = ''

@description('Shared origin-verify secret injected by Cloudflare Transform Rule (X-Origin-Verify) to block direct *.azurewebsites.net bypass.')
@secure()
param originVerifySecret string = ''

@description('Trusted proxy CIDRs for ForwardedHeadersOptions (comma-separated Cloudflare CIDRs when proxied).')
param trustedProxyCidrs string = ''

@description('Enable dry-run mode for 90-day photo retention cleanup (recommended true for initial 7 days).')
param photoRetentionDryRun bool = true

// ------------------------------------------------------------------------------
// 1. App Service Plan - Linux Free (F1)
// ------------------------------------------------------------------------------
// checkov:skip=CKV_AZURE_225: Zone redundancy is unsupported on App Service Free (F1) SKU.
resource appServicePlan 'Microsoft.Web/serverfarms@2023-12-01' = {
  name: planName
  location: location
  kind: 'linux'
  sku: {
    name: 'F1'
    tier: 'Free'
    capacity: 1
  }
  properties: {
    reserved: true // Mandatory for Linux App Service
  }
  tags: {
    'aspire-resource-name': 'dietdost-appservice-plan'
    environment: environment
    'cost-profile': 'appservice-free'
  }
}

// ------------------------------------------------------------------------------
// 2. Linux Web App (Custom Container from Public GHCR)
// ------------------------------------------------------------------------------
// checkov:skip=CKV_AZURE_17: Incoming client certificates would block browser/PWA clients; origin auth uses X-Origin-Verify header.
// checkov:skip=CKV_AZURE_16: EasyAuth AAD is not used; application enforces dual JWT Bearer + HttpOnly Cookie auth.
// checkov:skip=CKV_AZURE_222: Public network access cannot be disabled on App Service Free (F1) SKU (no Private Endpoints/VNet).
// checkov:skip=CKV_AZURE_71: Managed Identity is unsupported on App Service Free (F1) SKU.
resource webApp 'Microsoft.Web/sites@2023-12-01' = {
  name: appName
  location: location
  kind: 'app,linux,container'
  properties: {
    serverFarmId: appServicePlan.id
    httpsOnly: true
    clientAffinityEnabled: false
    siteConfig: {
      linuxFxVersion: 'DOCKER|${containerImage}'
      alwaysOn: false // F1 Free does not support AlwaysOn
      ftpsState: 'Disabled'
      minTlsVersion: '1.2'
      http20Enabled: true
      healthCheckPath: '/healthz'
      appSettings: [
        {
          name: 'WEBSITES_PORT'
          value: '8080'
        }
        {
          name: 'WEBSITES_ENABLE_APP_SERVICE_STORAGE'
          value: 'true' // Persists /home (1 GB free) for uploads and Data Protection keys
        }
        {
          name: 'DOCKER_ENABLE_CI'
          value: 'false'
        }
        {
          name: 'DOTNET_GCHeapHardLimit'
          value: '0x2EE00000' // ~750 MB ceiling to prevent OOM kills in F1 1 GB RAM
        }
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
          name: 'Database__Provider'
          value: databaseProvider
        }
        {
          name: 'ConnectionStrings__DefaultConnection'
          value: 'Data Source=/home/data/diet_dost.db'
        }
        {
          name: 'ConnectionStrings__DocumentDbConnection'
          value: documentDbConnectionString
        }
        {
          name: 'ConnectionStrings__AzureSqlConnection'
          value: azureSqlConnectionString
        }
        {
          name: 'Storage__WebRootPath'
          value: '/home/data/wwwroot'
        }
        {
          name: 'Storage__PhotoRetention__Enabled'
          value: 'true'
        }
        {
          name: 'Storage__PhotoRetention__DryRun'
          value: string(photoRetentionDryRun)
        }
        {
          name: 'Storage__PhotoRetention__GracePeriodDays'
          value: '7'
        }
        {
          name: 'Security__AllowDemoUsers'
          value: string(allowDemoUsers)
        }
        {
          name: 'Security__OriginVerifySecret'
          value: originVerifySecret
        }
        {
          name: 'ForwardedHeaders__TrustedProxyCidrs'
          value: trustedProxyCidrs
        }
        {
          name: 'KeyVault__VaultUri'
          value: '' // F1 Free does not support Managed Identity; secrets provided via App Service settings
        }
        {
          name: 'AI__Google__ApiKey'
          value: geminiApiKey
        }
        {
          name: 'Jwt__Key'
          value: jwtKey
        }
        {
          name: 'Auth__SuperAdminEmail'
          value: superAdminEmail
        }
        {
          name: 'Auth__SuperAdminPassword'
          value: superAdminPassword
        }
      ]
    }
  }
  tags: {
    'aspire-resource-name': 'dietdost-webapp'
    environment: environment
    'cost-profile': 'appservice-free'
  }
}

output webAppName string = webApp.name
output defaultHostName string = webApp.properties.defaultHostName
output appServicePlanName string = appServicePlan.name
