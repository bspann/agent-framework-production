@description('Environment name (dev, staging, prod)')
param environment string = 'prod'

@description('Location for all resources')
param location string = resourceGroup().location

@description('Azure OpenAI model deployment name')
param openAIDeploymentName string = 'gpt-4o'

@description('Azure OpenAI model capacity (TPM in thousands)')
param openAICapacity int = 40

var appName = 'agent-service-${environment}'
var openAIAccountName = 'openai-agents-${environment}'
var storageName = 'agentstorage${uniqueString(resourceGroup().id)}'
var appInsightsName = 'appinsights-${appName}'
var planName = 'plan-${appName}'

// ============================================
// Azure OpenAI
// ============================================
resource openAIAccount 'Microsoft.CognitiveServices/accounts@2023-10-01-preview' = {
  name: openAIAccountName
  location: location
  kind: 'OpenAI'
  sku: {
    name: 'S0'
  }
  properties: {
    customSubDomainName: openAIAccountName
    publicNetworkAccess: 'Enabled'  // Set to 'Disabled' for production with VNet
  }
}

resource gpt4Deployment 'Microsoft.CognitiveServices/accounts/deployments@2023-10-01-preview' = {
  parent: openAIAccount
  name: openAIDeploymentName
  sku: {
    name: 'Standard'
    capacity: openAICapacity
  }
  properties: {
    model: {
      format: 'OpenAI'
      name: 'gpt-4o'
      version: '2024-11-20'
    }
  }
}

// ============================================
// Storage Account (for sessions)
// ============================================
resource storageAccount 'Microsoft.Storage/storageAccounts@2023-01-01' = {
  name: storageName
  location: location
  sku: {
    name: 'Standard_LRS'
  }
  kind: 'StorageV2'
  properties: {
    minimumTlsVersion: 'TLS1_2'
    supportsHttpsTrafficOnly: true
  }
}

// ============================================
// Application Insights
// ============================================
resource appInsights 'Microsoft.Insights/components@2020-02-02' = {
  name: appInsightsName
  location: location
  kind: 'web'
  properties: {
    Application_Type: 'web'
    Request_Source: 'rest'
  }
}

// ============================================
// App Service Plan
// ============================================
resource appServicePlan 'Microsoft.Web/serverfarms@2023-01-01' = {
  name: planName
  location: location
  sku: {
    name: 'P1v3'
    tier: 'PremiumV3'
    capacity: 2
  }
  properties: {
    reserved: true  // Linux
  }
}

// ============================================
// App Service
// ============================================
resource appService 'Microsoft.Web/sites@2023-01-01' = {
  name: appName
  location: location
  identity: {
    type: 'SystemAssigned'
  }
  properties: {
    serverFarmId: appServicePlan.id
    httpsOnly: true
    siteConfig: {
      linuxFxVersion: 'DOTNETCORE|8.0'
      alwaysOn: true
      healthCheckPath: '/health'
      minTlsVersion: '1.2'
      appSettings: [
        {
          name: 'AzureOpenAI__Endpoint'
          value: openAIAccount.properties.endpoint
        }
        {
          name: 'AzureOpenAI__DeploymentName'
          value: openAIDeploymentName
        }
        {
          name: 'ApplicationInsights__ConnectionString'
          value: appInsights.properties.ConnectionString
        }
        {
          name: 'ConnectionStrings__Storage'
          value: 'DefaultEndpointsProtocol=https;AccountName=${storageAccount.name};EndpointSuffix=${az.environment().suffixes.storage};AccountKey=${storageAccount.listKeys().keys[0].value}'
        }
        {
          name: 'APPLICATIONINSIGHTS_CONNECTION_STRING'
          value: appInsights.properties.ConnectionString
        }
        {
          name: 'Budget__MaxTokensPerSession'
          value: '50000'
        }
      ]
    }
  }
}

// ============================================
// Role Assignment: App Service -> Azure OpenAI
// ============================================
@description('Cognitive Services OpenAI User role')
var cognitiveServicesOpenAIUser = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '5e0bd9bd-7b93-4f28-af87-19fc36ad61bd')

resource openAIRoleAssignment 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(openAIAccount.id, appService.id, cognitiveServicesOpenAIUser)
  scope: openAIAccount
  properties: {
    roleDefinitionId: cognitiveServicesOpenAIUser
    principalId: appService.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

// ============================================
// Role Assignment: App Service -> Storage
// ============================================
@description('Storage Table Data Contributor role')
var storageTableDataContributor = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '0a9a7e1f-b9d0-4cc4-a60d-0319b160aaa3')

resource storageRoleAssignment 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(storageAccount.id, appService.id, storageTableDataContributor)
  scope: storageAccount
  properties: {
    roleDefinitionId: storageTableDataContributor
    principalId: appService.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

// ============================================
// Autoscale Settings
// ============================================
resource autoScaleSettings 'Microsoft.Insights/autoscalesettings@2022-10-01' = {
  name: '${appName}-autoscale'
  location: location
  properties: {
    targetResourceUri: appServicePlan.id
    enabled: true
    profiles: [
      {
        name: 'Auto scale based on CPU'
        capacity: {
          minimum: '2'
          maximum: '10'
          default: '2'
        }
        rules: [
          {
            metricTrigger: {
              metricName: 'CpuPercentage'
              metricResourceUri: appServicePlan.id
              timeGrain: 'PT1M'
              statistic: 'Average'
              timeWindow: 'PT5M'
              timeAggregation: 'Average'
              operator: 'GreaterThan'
              threshold: 70
            }
            scaleAction: {
              direction: 'Increase'
              type: 'ChangeCount'
              value: '2'
              cooldown: 'PT5M'
            }
          }
          {
            metricTrigger: {
              metricName: 'CpuPercentage'
              metricResourceUri: appServicePlan.id
              timeGrain: 'PT1M'
              statistic: 'Average'
              timeWindow: 'PT10M'
              timeAggregation: 'Average'
              operator: 'LessThan'
              threshold: 30
            }
            scaleAction: {
              direction: 'Decrease'
              type: 'ChangeCount'
              value: '1'
              cooldown: 'PT10M'
            }
          }
        ]
      }
    ]
  }
}

// ============================================
// Outputs
// ============================================
output appUrl string = 'https://${appService.properties.defaultHostName}'
output appServiceName string = appService.name
output openAIEndpoint string = openAIAccount.properties.endpoint
output appInsightsConnectionString string = appInsights.properties.ConnectionString
