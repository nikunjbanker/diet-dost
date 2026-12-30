// ==============================================================================
// Copyright (c) 2026 diet-dost and/or its contributors.
// Licensed under the "GNU Affero General Public License v3.0 only" and
// the "Server Side Public License, v 1"; you may not use this file except
// in compliance with, at your election, the "GNU Affero General Public
// License v3.0 only" or the "Server Side Public License, v 1".
// ==============================================================================
// Diet-Dost Cloud Infrastructure as Code (Bicep) - Foundation Layer
// Target: ACA Managed Environment + Persistent Azure Files SMB Share + VNet Perimeter
// Pipeline: .github/workflows/azure-infra-deploy.yml (Aspire Infrastructure Pipeline)
// ==============================================================================

@description('Environment prefix for deployed resources (e.g. dev, prod).')
param environment string = 'dev'

@description('Azure region for all resources.')
param location string = resourceGroup().location

@description('Storage quota for Azure Files SMB share in GB (defaults to 1 GB for dev environment).')
param fileShareQuotaGb int = 1

@description('Optional explicit name for Azure Container Registry (ACR). If omitted, an auto-generated unique name is used.')
param acrName string = ''

@description('Optional explicit name for Azure Key Vault. If omitted, an auto-generated unique name is used.')
param keyVaultName string = ''

@description('Name of the delegated subnet for Azure Container Apps infrastructure.')
param acaSubnetName string = 'snet-aca-infra'

@description('Flag indicating whether Azure SQL Serverless Free Tier database should be provisioned (default true for AzureSql database provider).')
param deployAzureSql bool = true

@description('Optional explicit name for Azure SQL Server. If omitted, a unique name is derived.')
param sqlServerName string = ''

@description('SQL Server Administrator login username (SQL Authentication).')
param sqlAdminLogin string = 'sqladmin'

@description('SQL Server Administrator login password (SQL Authentication).')
@secure()
param sqlAdminPassword string = ''

@description('Flag indicating whether Azure DocumentDB (Free Tier - 32 GB dedicated storage) should be provisioned.')
param deployDocumentDb bool = false

@description('Optional explicit name for Azure DocumentDB cluster. If omitted, a unique name is derived.')
param documentDbClusterName string = ''

@description('Administrator login username for DocumentDB cluster.')
param documentDbAdminLogin string = 'docdbadmin'

@description('Administrator login password for DocumentDB cluster.')
@secure()
param documentDbAdminPassword string = ''

@description('Hosting cost profile: aca-free (default zero-cost No-VNet ACA), appservice-free (Linux F1 backup), or aca-standard (legacy VNet + ACR + LB).')
@allowed([
  'aca-free'
  'appservice-free'
  'aca-standard'
])
param hostingTarget string = 'aca-free'

@description('Provision VNet, NSG, and VNet-inject ACA (incurs Standard Load Balancer + Static Public IP charges; automatically true for aca-standard).')
param enableVnet bool = false

@description('Provision Azure Container Registry Basic SKU (automatically true for aca-standard; false uses free public GHCR).')
param enableAcr bool = false

@description('Provision Azure Storage Account and Azure Files SMB 3.1.1 share (default true for persistent photos & Data Protection keys).')
param enableStorage bool = true

@description('Key Vault soft-delete retention days (90 for new vaults; immutable once set on existing vaults).')
param keyVaultSoftDeleteRetentionInDays int = 90

@description('Optional IP rules for Key Vault firewall when VNet is disabled (e.g. non-VNet ACA outbound IPs). Keeps defaultAction Deny when populated.')
param keyVaultIpRules array = []

@description('Optional IP rules for Storage Account firewall when VNet is disabled.')
param storageIpRules array = []

@description('Log Analytics daily ingestion cap in GB (0.15 GB/day ~ 4.5 GB/mo stays inside the 5 GB/mo free tier).')
param logAnalyticsDailyQuotaGb string = '0.15'

@description('Monthly Azure Cost Management budget alert ceiling in INR.')
param budgetAmountInr int = 500

@description('Optional email address to receive Azure Budget alert notifications (20%, 50%, 100%).')
param budgetAlertEmail string = ''

@description('ISO start date (first of month) for the monthly Azure Budget alert.')
param budgetStartDate string = '2027-01-01'

@description('Optional client IP address of local developer workstation to permit through SQL Server and DocumentDB firewall.')
param allowedClientIp string = ''

var useVnet = enableVnet || hostingTarget == 'aca-standard'
var useAcr = enableAcr || hostingTarget == 'aca-standard'
var useStorage = enableStorage || hostingTarget == 'aca-standard'

var uniqueSuffix = uniqueString(resourceGroup().id)
var storageAccountName = take('stgdost${environment}${uniqueSuffix}', 24)
var sanitizedAcrName = replace(replace(toLower(acrName), '-', ''), '_', '')
var actualAcrName = !empty(sanitizedAcrName) ? sanitizedAcrName : take('crdost${environment}${uniqueSuffix}', 50)
var sanitizedKeyVaultName = replace(replace(toLower(keyVaultName), '-', ''), '_', '')
var actualKeyVaultName = !empty(sanitizedKeyVaultName) ? sanitizedKeyVaultName : take('kvdost${environment}${uniqueSuffix}', 24)
var fileShareName = 'dietdost-data-${environment}'
var logAnalyticsName = 'log-dietdost-${environment}'
var appInsightsName = 'appi-dietdost-${environment}'
var acaEnvName = 'cae-dietdost-${environment}'
var vnetName = 'vnet-dietdost-${environment}'
var nsgName = 'nsg-dietdost-${environment}'

var storageNetworkAcls = useVnet ? {
  defaultAction: 'Deny'
  bypass: 'AzureServices'
  virtualNetworkRules: [
    {
      id: acaSubnet.id
      action: 'Allow'
    }
  ]
} : (!empty(storageIpRules) ? {
  defaultAction: 'Deny'
  bypass: 'AzureServices'
  ipRules: storageIpRules
} : {
  defaultAction: 'Allow'
  bypass: 'AzureServices'
})

var kvNetworkAcls = useVnet ? {
  defaultAction: 'Deny'
  bypass: 'AzureServices'
  virtualNetworkRules: [
    {
      id: acaSubnet.id
    }
  ]
} : (!empty(keyVaultIpRules) ? {
  defaultAction: 'Deny'
  bypass: 'AzureServices'
  ipRules: keyVaultIpRules
} : {
  defaultAction: 'Allow'
  bypass: 'AzureServices'
})

// ------------------------------------------------------------------------------
// 1. Network Security Group (NSG) with Zero-Trust Subnet Isolation
// ------------------------------------------------------------------------------
resource nsg 'Microsoft.Network/networkSecurityGroups@2023-05-01' = if (useVnet) {
  name: nsgName
  location: location
  properties: {
    securityRules: [
      {
        name: 'Allow-HTTPS-Inbound'
        properties: {
          priority: 100
          direction: 'Inbound'
          access: 'Allow'
          protocol: 'Tcp'
          sourceAddressPrefix: '*'
          sourcePortRange: '*'
          destinationAddressPrefix: '*'
          destinationPortRange: '443'
        }
      }
      {
        name: 'Allow-AzureLoadBalancer-Inbound'
        properties: {
          priority: 110
          direction: 'Inbound'
          access: 'Allow'
          protocol: '*'
          sourceAddressPrefix: 'AzureLoadBalancer'
          sourcePortRange: '*'
          destinationAddressPrefix: '*'
          destinationPortRange: '*'
        }
      }
      {
        name: 'Allow-VNet-Internal-Inbound'
        properties: {
          priority: 120
          direction: 'Inbound'
          access: 'Allow'
          protocol: '*'
          sourceAddressPrefix: 'VirtualNetwork'
          sourcePortRange: '*'
          destinationAddressPrefix: 'VirtualNetwork'
          destinationPortRange: '*'
        }
      }
      {
        name: 'Deny-All-Other-Inbound'
        properties: {
          priority: 4000
          direction: 'Inbound'
          access: 'Deny'
          protocol: '*'
          sourceAddressPrefix: '*'
          sourcePortRange: '*'
          destinationAddressPrefix: '*'
          destinationPortRange: '*'
        }
      }
      {
        name: 'Allow-Storage-SMB-Outbound'
        properties: {
          priority: 100
          direction: 'Outbound'
          access: 'Allow'
          protocol: 'Tcp'
          sourceAddressPrefix: '*'
          sourcePortRange: '*'
          destinationAddressPrefix: 'Storage'
          destinationPortRange: '445'
        }
      }
      {
        name: 'Allow-SQL-Outbound'
        properties: {
          priority: 105
          direction: 'Outbound'
          access: 'Allow'
          protocol: 'Tcp'
          sourceAddressPrefix: '*'
          sourcePortRange: '*'
          destinationAddressPrefix: 'Sql'
          destinationPortRanges: [
            '1433'
            '11000-11999'
          ]
        }
      }
      {
        name: 'Allow-DocumentDB-Outbound'
        properties: {
          priority: 107
          direction: 'Outbound'
          access: 'Allow'
          protocol: 'Tcp'
          sourceAddressPrefix: '*'
          sourcePortRange: '*'
          destinationAddressPrefix: 'AzureCloud'
          destinationPortRanges: [
            '10250-10265'
            '27017'
          ]
        }
      }
      {
        name: 'Allow-AzureCloud-HTTPS-Outbound'
        properties: {
          priority: 110
          direction: 'Outbound'
          access: 'Allow'
          protocol: 'Tcp'
          sourceAddressPrefix: '*'
          sourcePortRange: '*'
          destinationAddressPrefix: 'AzureCloud'
          destinationPortRange: '443'
        }
      }
      {
        name: 'Allow-DNS-Outbound'
        properties: {
          priority: 120
          direction: 'Outbound'
          access: 'Allow'
          protocol: '*'
          sourceAddressPrefix: '*'
          sourcePortRange: '*'
          destinationAddressPrefix: '*'
          destinationPortRange: '53'
        }
      }
      {
        name: 'Allow-NTP-Outbound'
        properties: {
          priority: 130
          direction: 'Outbound'
          access: 'Allow'
          protocol: 'Udp'
          sourceAddressPrefix: '*'
          sourcePortRange: '*'
          destinationAddressPrefix: '*'
          destinationPortRange: '123'
        }
      }
      {
        name: 'Allow-Internet-HTTPS-Outbound'
        properties: {
          priority: 140
          direction: 'Outbound'
          access: 'Allow'
          protocol: 'Tcp'
          sourceAddressPrefix: '*'
          sourcePortRange: '*'
          destinationAddressPrefix: 'Internet'
          destinationPortRange: '443'
        }
      }
      {
        name: 'Allow-VNet-Internal-Outbound'
        properties: {
          priority: 150
          direction: 'Outbound'
          access: 'Allow'
          protocol: '*'
          sourceAddressPrefix: 'VirtualNetwork'
          sourcePortRange: '*'
          destinationAddressPrefix: 'VirtualNetwork'
          destinationPortRange: '*'
        }
      }
      {
        name: 'Deny-All-Other-Outbound'
        properties: {
          priority: 4000
          direction: 'Outbound'
          access: 'Deny'
          protocol: '*'
          sourceAddressPrefix: '*'
          sourcePortRange: '*'
          destinationAddressPrefix: '*'
          destinationPortRange: '*'
        }
      }
    ]
  }
}

// ------------------------------------------------------------------------------
// 2. Virtual Network with Delegated Subnet for ACA and Storage Service Endpoint
// ------------------------------------------------------------------------------
resource vnet 'Microsoft.Network/virtualNetworks@2023-05-01' = if (useVnet) {
  name: vnetName
  location: location
  properties: {
    addressSpace: {
      addressPrefixes: [
        '10.0.0.0/16'
      ]
    }
    subnets: [
      {
        name: acaSubnetName
        properties: {
          addressPrefix: '10.0.0.0/23'
          networkSecurityGroup: {
            id: nsg.id
          }
          delegations: [
            {
              name: 'aca-delegation'
              properties: {
                serviceName: 'Microsoft.App/environments'
              }
            }
          ]
          serviceEndpoints: [
            {
              service: 'Microsoft.Storage'
            }
            {
              service: 'Microsoft.KeyVault'
            }
            {
              service: 'Microsoft.Sql'
            }
          ]
        }
      }
    ]
  }
}

resource acaSubnet 'Microsoft.Network/virtualNetworks/subnets@2023-05-01' existing = {
  parent: vnet
  name: acaSubnetName
}

// ------------------------------------------------------------------------------
// 3. Azure Storage Account with Azure Files SMB 3.1.1 Encrypted Share
// ------------------------------------------------------------------------------
// checkov:skip=CKV_AZURE_43: Storage account uses uniqueString prefix compliant with Azure 3-24 char naming rules.
resource storageAccount 'Microsoft.Storage/storageAccounts@2023-01-01' = if (useStorage) {
  name: storageAccountName
  location: location
  sku: {
    name: 'Standard_LRS'
  }
  kind: 'StorageV2'
  properties: {
    minimumTlsVersion: 'TLS1_2'
    supportsHttpsTrafficOnly: true
    allowBlobPublicAccess: false
    networkAcls: storageNetworkAcls
  }
  dependsOn: [
    #disable-next-line no-unnecessary-dependson
    vnet
  ]
}

resource fileServices 'Microsoft.Storage/storageAccounts/fileServices@2023-01-01' = if (useStorage) {
  parent: storageAccount
  name: 'default'
  properties: {
    shareDeleteRetentionPolicy: {
      enabled: true
      days: 7
    }
    protocolSettings: {
      smb: {
        versions: 'SMB3.1.1'
        channelEncryption: 'AES-128-GCM;AES-256-GCM'
        kerberosTicketEncryption: 'AES-256'
        authenticationMethods: 'NTLMv2;Kerberos'
      }
    }
  }
}

resource fileShare 'Microsoft.Storage/storageAccounts/fileServices/shares@2023-01-01' = if (useStorage) {
  parent: fileServices
  name: fileShareName
  properties: {
    shareQuota: fileShareQuotaGb
  }
}

// ------------------------------------------------------------------------------
// 4. Log Analytics Workspace (Daily Cap Keeps Ingestion Within 5 GB/mo Free Tier)
// ------------------------------------------------------------------------------
resource logAnalytics 'Microsoft.OperationalInsights/workspaces@2022-10-01' = {
  name: logAnalyticsName
  location: location
  properties: {
    sku: {
      name: 'PerGB2018'
    }
    retentionInDays: 30
    workspaceCapping: {
      dailyQuotaGb: json(logAnalyticsDailyQuotaGb)
    }
  }
}

// ------------------------------------------------------------------------------
// 4b. Azure Application Insights (Workspace-based, Entra ID Only / DisableLocalAuth)
// ------------------------------------------------------------------------------
resource appInsights 'Microsoft.Insights/components@2020-02-02' = {
  name: appInsightsName
  location: location
  kind: 'web'
  properties: {
    Application_Type: 'web'
    WorkspaceResourceId: logAnalytics.id
    DisableLocalAuth: true
    publicNetworkAccessForIngestion: 'Enabled'
    publicNetworkAccessForQuery: 'Enabled'
  }
  tags: {
    'aspire-resource-name': 'dietdost-appinsights'
    environment: environment
  }
}

// ------------------------------------------------------------------------------
// 5. Azure Container Apps Managed Environment
//    Note: vnetConfiguration is omitted in aca-free to eliminate billable
//    Standard Load Balancer (capp-svc-lb) and Static Public IP (capp-svc-lb-ip).
// ------------------------------------------------------------------------------
resource acaEnvironment 'Microsoft.App/managedEnvironments@2024-03-01' = if (hostingTarget != 'appservice-free') {
  name: acaEnvName
  location: location
  properties: {
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: {
        customerId: logAnalytics.properties.customerId
        sharedKey: logAnalytics.listKeys().primarySharedKey
      }
    }
    vnetConfiguration: useVnet ? {
      internal: false
      infrastructureSubnetId: acaSubnet.id
    } : null
  }
  dependsOn: [
    #disable-next-line no-unnecessary-dependson
    vnet
  ]
}

// ------------------------------------------------------------------------------
// 6. Durable Storage Mount Link (Azure Files SMB -> ACA Environment)
// ------------------------------------------------------------------------------
resource envStorage 'Microsoft.App/managedEnvironments/storages@2024-03-01' = if (useStorage && hostingTarget != 'appservice-free') {
  parent: acaEnvironment
  name: 'dietdoststorage'
  properties: {
    azureFile: {
      accountName: storageAccount.name
      #disable-next-line BCP422
      accountKey: storageAccount.listKeys().keys[0].value
      shareName: fileShare.name
      accessMode: 'ReadWrite'
    }
  }
}

// ------------------------------------------------------------------------------
// 7. Azure Container Registry (ACR) - Optional (aca-standard only; free GHCR is default)
// ------------------------------------------------------------------------------
// checkov:skip=CKV_AZURE_139: ACR Basic SKU used for cost optimization in development; Premium SKU required for private networking.
// checkov:skip=CKV_AZURE_163: Vulnerability scanning requires Microsoft Defender for Containers on ACR Premium tier.
// checkov:skip=CKV_AZURE_166: Quarantine and content trust require ACR Premium SKU.
resource acr 'Microsoft.ContainerRegistry/registries@2023-01-01-preview' = if (useAcr) {
  name: actualAcrName
  location: location
  sku: {
    name: 'Basic'
  }
  properties: {
    adminUserEnabled: false
  }
  tags: {
    'aspire-resource-name': 'cae-dietdost-acr'
    environment: environment
  }
}

// ------------------------------------------------------------------------------
// 8. Azure Key Vault & User-Assigned Managed Identity for Secure Cloud Secrets
// ------------------------------------------------------------------------------
resource managedIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: 'id-dietdost-${environment}'
  location: location
  tags: {
    'aspire-resource-name': 'dietdost-identity'
    environment: environment
  }
}

// Built-in Role Definition: AcrPull (7f951dda-4ed3-4680-a7ca-43fe172d538d)
resource acrPullRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (useAcr) {
  name: guid(acr.id, managedIdentity.id, '7f951dda-4ed3-4680-a7ca-43fe172d538d')
  scope: acr
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '7f951dda-4ed3-4680-a7ca-43fe172d538d')
    principalId: managedIdentity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

// checkov:skip=CKV_AZURE_109: Key Vault firewall defaultAction Allow is required for GitHub Actions runners / non-VNet ACA when ipRules are empty in dev tier.
// checkov:skip=CKV_AZURE_189: Key Vault public network access is required for CI/CD automation without private self-hosted runners in dev tier.
resource keyVault 'Microsoft.KeyVault/vaults@2023-07-01' = {
  name: actualKeyVaultName
  location: location
  properties: {
    sku: {
      family: 'A'
      name: 'standard'
    }
    tenantId: subscription().tenantId
    enableRbacAuthorization: true
    enableSoftDelete: true
    softDeleteRetentionInDays: keyVaultSoftDeleteRetentionInDays
    enablePurgeProtection: true
    networkAcls: kvNetworkAcls
  }
  dependsOn: [
    #disable-next-line no-unnecessary-dependson
    vnet
  ]
  tags: {
    'aspire-resource-name': 'dietdost-kv'
    environment: environment
  }
}

// Built-in Role Definition: Key Vault Crypto User (14b46e9e-c2b7-41b4-b07b-48a6f609e37c)
// Enables ProtectKeysWithAzureKeyVault for encrypting ASP.NET Core Data Protection key ring.
resource keyVaultCryptoUserRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(keyVault.id, managedIdentity.id, '14b46e9e-c2b7-41b4-b07b-48a6f609e37c')
  scope: keyVault
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '14b46e9e-c2b7-41b4-b07b-48a6f609e37c')
    principalId: managedIdentity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

// Standard software-protected RSA key for Data Protection key wrapping (zero fixed monthly fee)
resource dataProtectionKey 'Microsoft.KeyVault/vaults/keys@2023-07-01' = {
  parent: keyVault
  name: 'dataprotection-key'
  properties: {
    kty: 'RSA'
    keySize: 2048
    keyOps: [
      'wrapKey'
      'unwrapKey'
    ]
  }
}

// Built-in Role Definition: Key Vault Secrets User (4633458b-17de-408a-b874-0445c86b69e6)
resource keyVaultSecretsUserRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(keyVault.id, managedIdentity.id, '4633458b-17de-408a-b874-0445c86b69e6')
  scope: keyVault
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '4633458b-17de-408a-b874-0445c86b69e6')
    principalId: managedIdentity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

// Built-in Role Definition: Monitoring Metrics Publisher (3913510d-42f4-4e42-8a64-420c390055eb)
// Enables User-Assigned Managed Identity to ingest telemetry with DisableLocalAuth: true
resource appiMonitoringPublisherRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(appInsights.id, managedIdentity.id, '3913510d-42f4-4e42-8a64-420c390055eb')
  scope: appInsights
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '3913510d-42f4-4e42-8a64-420c390055eb')
    principalId: managedIdentity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

// ------------------------------------------------------------------------------
// 9. Key Vault Diagnostic Logging (Audit Security Baseline)
// ------------------------------------------------------------------------------
resource keyVaultDiagnostics 'Microsoft.Insights/diagnosticSettings@2021-05-01-preview' = {
  name: 'diag-kv-${environment}'
  scope: keyVault
  properties: {
    workspaceId: logAnalytics.id
    logs: [
      {
        category: 'AuditEvent'
        enabled: true
      }
      {
        category: 'AzurePolicyEvaluationDetails'
        enabled: true
      }
    ]
    metrics: [
      {
        category: 'AllMetrics'
        enabled: true
      }
    ]
  }
}

// ------------------------------------------------------------------------------
// 10. Automated Security Metric Alert: Key Vault Unauthorized Access
// ------------------------------------------------------------------------------
resource keyVaultUnauthorizedAlert 'Microsoft.Insights/metricAlerts@2018-03-01' = {
  name: 'alert-kv-unauthorized-${environment}'
  location: 'global'
  properties: {
    description: 'Alert when Key Vault unauthorized requests (401/403) exceed security baseline threshold.'
    severity: 1
    enabled: true
    scopes: [
      keyVault.id
    ]
    evaluationFrequency: 'PT5M'
    windowSize: 'PT5M'
    criteria: {
      'odata.type': 'Microsoft.Azure.Monitor.SingleResourceMultipleMetricCriteria'
      allOf: [
        {
          name: 'HighUnauthorizedRequests'
          metricNamespace: 'Microsoft.KeyVault/vaults'
          metricName: 'ServiceApiResult'
          dimensions: [
            {
              name: 'StatusCode'
              operator: 'Include'
              values: [
                '401'
                '403'
              ]
            }
          ]
          operator: 'GreaterThan'
          threshold: 5
          timeAggregation: 'Total'
          criterionType: 'StaticThresholdCriterion'
        }
      ]
    }
  }
}

// ------------------------------------------------------------------------------
// 10b. Automated Security Metric Alert: Key Vault Secret Modifications (Free Quota)
// ------------------------------------------------------------------------------
resource keyVaultSecretChangesAlert 'Microsoft.Insights/metricAlerts@2018-03-01' = {
  name: 'alert-kv-secret-changes-${environment}'
  location: 'global'
  properties: {
    description: 'Alert when Key Vault secrets are written, deleted, or purged unexpectedly.'
    severity: 2
    enabled: true
    scopes: [
      keyVault.id
    ]
    evaluationFrequency: 'PT5M'
    windowSize: 'PT15M'
    criteria: {
      'odata.type': 'Microsoft.Azure.Monitor.SingleResourceMultipleMetricCriteria'
      allOf: [
        {
          name: 'SecretMutationEvents'
          metricNamespace: 'Microsoft.KeyVault/vaults'
          metricName: 'ServiceApiHit'
          dimensions: [
            {
              name: 'ActivityName'
              operator: 'Include'
              values: [
                'SecretSet'
                'SecretDelete'
                'SecretPurge'
              ]
            }
          ]
          operator: 'GreaterThan'
          threshold: 0
          timeAggregation: 'Count'
          criterionType: 'StaticThresholdCriterion'
        }
      ]
    }
  }
}

// ------------------------------------------------------------------------------
// 10c. Monthly Azure Cost Budget Alert (Free - Zero-Cost Guardrail)
// ------------------------------------------------------------------------------
resource monthlyBudget 'Microsoft.Consumption/budgets@2023-05-01' = if (!empty(budgetAlertEmail)) {
  name: 'budget-dietdost-${environment}'
  properties: {
    category: 'Cost'
    amount: budgetAmountInr
    timeGrain: 'Monthly'
    timePeriod: {
      startDate: budgetStartDate
    }
    notifications: {
      actual_20_percent: {
        enabled: true
        operator: 'GreaterThan'
        threshold: 20
        contactEmails: [
          budgetAlertEmail
        ]
      }
      actual_50_percent: {
        enabled: true
        operator: 'GreaterThan'
        threshold: 50
        contactEmails: [
          budgetAlertEmail
        ]
      }
      actual_100_percent: {
        enabled: true
        operator: 'GreaterThan'
        threshold: 100
        contactEmails: [
          budgetAlertEmail
        ]
      }
    }
  }
}

// ------------------------------------------------------------------------------
// 11. Azure SQL Serverless Free Tier Database Module
// ------------------------------------------------------------------------------
module sql 'sql.bicep' = if (deployAzureSql) {
  name: 'sql-deployment'
  params: {
    environment: environment
    location: location
    sqlServerName: sqlServerName
    sqlAdminLogin: sqlAdminLogin
    sqlAdminPassword: sqlAdminPassword
    acaSubnetId: useVnet ? acaSubnet.id : ''
    keyVaultName: keyVault.name
    allowedClientIp: allowedClientIp
  }
  dependsOn: [
    #disable-next-line no-unnecessary-dependson
    keyVault
    #disable-next-line no-unnecessary-dependson
    vnet
  ]
}

// ------------------------------------------------------------------------------
// 12. Azure DocumentDB (Free Tier) Module
// ------------------------------------------------------------------------------
module documentdb 'documentdb.bicep' = if (deployDocumentDb) {
  name: 'documentdb-deployment'
  params: {
    environment: environment
    location: location
    clusterName: documentDbClusterName
    adminLogin: documentDbAdminLogin
    adminPassword: documentDbAdminPassword
    keyVaultName: keyVault.name
    allowedClientIp: allowedClientIp
    containerAppOutboundIp: acaEnvironment.?properties.staticIp ?? ''
    allowAllAzureServices: true
  }
  dependsOn: [
    #disable-next-line no-unnecessary-dependson
    keyVault
    #disable-next-line no-unnecessary-dependson
    acaEnvironment
  ]
}

// ------------------------------------------------------------------------------
// Outputs for Application Deployment Pipeline
// ------------------------------------------------------------------------------
output acaEnvironmentId string = acaEnvironment.?id ?? ''
output acaEnvironmentName string = acaEnvironment.?name ?? ''
output customDomainVerificationId string = acaEnvironment.?properties.customDomainConfiguration.customDomainVerificationId ?? ''
output staticIp string = acaEnvironment.?properties.staticIp ?? ''
output storageAccountName string = storageAccount.?name ?? ''
output fileShareName string = fileShare.?name ?? ''
output storageMountName string = envStorage.?name ?? ''
output acrName string = acr.?name ?? ''
output acrLoginServer string = acr.?properties.loginServer ?? ''
output keyVaultName string = keyVault.name
output keyVaultUri string = keyVault.properties.vaultUri
output dataProtectionKeyUri string = dataProtectionKey.properties.keyUri
output managedIdentityId string = managedIdentity.id
output managedIdentityClientId string = managedIdentity.properties.clientId
output nsgId string = nsg.?id ?? ''
output nsgName string = nsg.?name ?? ''
output acaSubnetId string = useVnet ? acaSubnet.id : ''
output acaSubnetName string = useVnet ? acaSubnetName : ''
output appInsightsName string = appInsights.name
output appInsightsId string = appInsights.id
output appInsightsConnectionString string = appInsights.properties.ConnectionString
output sqlServerFqdn string = sql.?outputs.sqlServerFqdn ?? ''
output sqlServerName string = sql.?outputs.sqlServerName ?? ''
output sqlDatabaseName string = sql.?outputs.sqlDatabaseName ?? ''
output sqlPort int = sql.?outputs.databasePort ?? 1433
output azureSqlConnectionStringSecretName string = sql.?outputs.connectionStringSecretName ?? ''
output documentDbClusterName string = documentdb.?outputs.clusterName ?? ''
output documentDbClusterFqdn string = documentdb.?outputs.clusterFqdn ?? ''
output documentDbPort int = documentdb.?outputs.databasePort ?? 27017
output documentDbConnectionStringSecretName string = documentdb.?outputs.connectionStringSecretName ?? ''
