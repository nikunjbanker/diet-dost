// ==============================================================================
// Copyright (c) 2026 diet-dost and/or its contributors.
// Licensed under the "GNU Affero General Public License v3.0 only" and
// the "Server Side Public License, v 1"; you may not use this file except
// in compliance with, at your election, the "GNU Affero General Public
// License v3.0 only" or the "Server Side Public License, v 1".
// ==============================================================================
// Diet-Dost End-to-End Composite Infrastructure as Code (Bicep)
// Composes: infra/dev/infra.bicep (Foundation) + infra/dev/app.bicep (Workload)
// ==============================================================================

@description('Environment prefix for deployed resources (e.g. dev, prod).')
param environment string = 'dev'

@description('Azure region for all resources.')
param location string = resourceGroup().location

@description('Name of the Container App.')
param appName string = 'app-dietdost-web-${environment}'

@description('Container image reference (e.g. <registry>.azurecr.io/diet-dost-web:latest).')
param containerImage string = 'mcr.microsoft.com/dotnet/samples:aspnetapp'

@description('Custom domain name to bind (e.g. dev.diet-dost.in).')
param customDomain string = '${environment}.diet-dost.in'

@description('Flag indicating whether the custom domain binding should be applied directly in Bicep.')
param enableCustomDomain bool = false

@description('Flag indicating whether 5-tier demo user accounts are enabled for showcase testing.')
param allowDemoUsers bool = true

@description('Storage quota for Azure Files SMB share in GB (defaults to 1 GB for dev environment).')
param fileShareQuotaGb int = 1

@description('Optional explicit name for Azure Container Registry (ACR). If omitted, an auto-generated unique name is used.')
param acrName string = ''

@description('Optional explicit name for Azure Key Vault. If omitted, an auto-generated unique name is used.')
param keyVaultName string = ''

@description('Name of the delegated subnet for Azure Container Apps infrastructure.')
param acaSubnetName string = 'snet-aca-infra'

@description('Optional Gemini API Key for AI nutrition feedback.')
@secure()
param geminiApiKey string = ''

@description('Hosting cost profile: aca-free (default zero-cost No-VNet ACA), appservice-free (Linux F1 backup), or aca-standard (legacy VNet + ACR + LB).')
@allowed([
  'aca-free'
  'appservice-free'
  'aca-standard'
])
param hostingTarget string = 'aca-free'

@description('Provision VNet, NSG, and VNet-inject ACA (automatically true for aca-standard).')
param enableVnet bool = false

@description('Provision Azure Container Registry Basic SKU (automatically true for aca-standard).')
param enableAcr bool = false

@description('Provision Azure Storage Account and Azure Files SMB share (default true for photos & DP keys).')
param enableStorage bool = true

@description('Minimum ACA replicas (0 = scale-to-zero free grant).')
param minReplicas int = 0

@description('CPU allocation per ACA replica.')
param cpu string = '0.5'

@description('Memory allocation per ACA replica.')
param memory string = '1.0Gi'

@description('Database persistence provider (Sqlite, AzureSql, SqlServer, DocumentDb).')
param databaseProvider string = 'DocumentDb'

@description('Optional Azure SQL Connection String (for Managed Identity or SQL auth).')
@secure()
param azureSqlConnectionString string = ''

@description('Flag indicating whether Azure SQL Serverless Free Tier database should be provisioned.')
param deployAzureSql bool = false

@description('Optional explicit name for Azure SQL Server. If omitted, a unique name is derived.')
param sqlServerName string = ''

@description('SQL Server Administrator login username (SQL Authentication).')
param sqlAdminLogin string = 'sqladmin'

@description('SQL Server Administrator login password (SQL Authentication).')
@secure()
param sqlAdminPassword string = ''

@description('Flag indicating whether Azure DocumentDB (Free Tier - 32 GB dedicated storage) should be provisioned.')
param deployDocumentDb bool = true

@description('Optional explicit name for Azure DocumentDB cluster. If omitted, a unique name is derived.')
param documentDbClusterName string = ''

@description('Administrator login username for DocumentDB cluster.')
param documentDbAdminLogin string = 'docdbadmin'

@description('Administrator login password for DocumentDB cluster.')
@secure()
param documentDbAdminPassword string = ''

@description('Optional DocumentDB Connection String (for MongoDB auth).')
@secure()
param documentDbConnectionString string = ''

@description('Optional client IP address of local developer workstation to permit through SQL Server and DocumentDB firewall.')
param allowedClientIp string = ''

// 1. Foundation Infrastructure (Storage SMB 3.1.1, Log Analytics Cap, Key Vault, Identity, Optional VNet/ACR)
module foundation 'infra.bicep' = {
  name: 'foundation-deployment'
  params: {
    environment: environment
    location: location
    fileShareQuotaGb: fileShareQuotaGb
    acrName: acrName
    keyVaultName: keyVaultName
    acaSubnetName: acaSubnetName
    hostingTarget: hostingTarget
    enableVnet: enableVnet
    enableAcr: enableAcr
    enableStorage: enableStorage
    deployAzureSql: deployAzureSql
    sqlServerName: sqlServerName
    sqlAdminLogin: sqlAdminLogin
    sqlAdminPassword: sqlAdminPassword
    deployDocumentDb: deployDocumentDb
    documentDbClusterName: documentDbClusterName
    documentDbAdminLogin: documentDbAdminLogin
    documentDbAdminPassword: documentDbAdminPassword
    allowedClientIp: allowedClientIp
  }
}

// 2. Application Workload (ACA Consumption Default)
module workload 'app.bicep' = if (hostingTarget != 'appservice-free') {
  name: 'workload-deployment'
  params: {
    environment: environment
    location: location
    appName: appName
    acaEnvironmentId: foundation.outputs.acaEnvironmentId
    containerImage: containerImage
    customDomain: customDomain
    enableCustomDomain: enableCustomDomain
    allowDemoUsers: allowDemoUsers
    minReplicas: hostingTarget == 'aca-standard' ? max(minReplicas, 1) : minReplicas
    cpu: cpu
    memory: memory
    enableStorageMount: enableStorage || hostingTarget == 'aca-standard'
    enableRegistryAuth: enableAcr || hostingTarget == 'aca-standard'
    storageMountName: !empty(foundation.outputs.storageMountName) ? foundation.outputs.storageMountName : 'dietdoststorage'
    geminiApiKey: geminiApiKey
    keyVaultUri: foundation.outputs.keyVaultUri
    dataProtectionKeyVaultKeyUri: foundation.outputs.dataProtectionKeyUri
    managedIdentityId: foundation.outputs.managedIdentityId
    managedIdentityClientId: foundation.outputs.managedIdentityClientId
    appInsightsConnectionString: foundation.outputs.appInsightsConnectionString
    databaseProvider: databaseProvider
    azureSqlConnectionString: azureSqlConnectionString
    documentDbConnectionString: documentDbConnectionString
  }
}

// 2b. Optional App Service Free (F1 Linux) Workload
module appServiceWorkload 'appservice.bicep' = if (hostingTarget == 'appservice-free') {
  name: 'appservice-workload-deployment'
  params: {
    environment: environment
    location: location
    appName: appName
    containerImage: containerImage
    allowDemoUsers: allowDemoUsers
    databaseProvider: databaseProvider
    documentDbConnectionString: documentDbConnectionString
    azureSqlConnectionString: azureSqlConnectionString
    geminiApiKey: geminiApiKey
  }
}

// Outputs
output appFqdn string = workload.?outputs.appFqdn ?? (appServiceWorkload.?outputs.defaultHostName ?? '')
output customDomainVerificationId string = foundation.outputs.customDomainVerificationId
output staticIp string = foundation.outputs.staticIp
output storageAccountName string = foundation.outputs.storageAccountName
output fileShareName string = foundation.outputs.fileShareName
output acaEnvironmentName string = foundation.outputs.acaEnvironmentName
output containerAppName string = workload.?outputs.containerAppName ?? (appServiceWorkload.?outputs.webAppName ?? '')
output acrName string = foundation.outputs.acrName
output acrLoginServer string = foundation.outputs.acrLoginServer
output keyVaultName string = foundation.outputs.keyVaultName
output keyVaultUri string = foundation.outputs.keyVaultUri
output managedIdentityId string = foundation.outputs.managedIdentityId
output acaSubnetId string = foundation.outputs.acaSubnetId
output acaSubnetName string = foundation.outputs.acaSubnetName
output appInsightsName string = foundation.outputs.appInsightsName
output appInsightsId string = foundation.outputs.appInsightsId
output appInsightsConnectionString string = foundation.outputs.appInsightsConnectionString
output sqlServerFqdn string = foundation.outputs.sqlServerFqdn
output sqlServerName string = foundation.outputs.sqlServerName
output sqlDatabaseName string = foundation.outputs.sqlDatabaseName
output sqlPort int = foundation.outputs.?sqlPort ?? 1433
output documentDbClusterName string = foundation.outputs.documentDbClusterName
output documentDbClusterFqdn string = foundation.outputs.documentDbClusterFqdn
output documentDbPort int = foundation.outputs.?documentDbPort ?? 27017
output documentDbConnectionStringSecretName string = foundation.outputs.documentDbConnectionStringSecretName
