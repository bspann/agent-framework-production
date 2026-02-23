# Agent Framework Production Patterns

Production-ready deployment patterns for Microsoft Agent Framework on Azure.

Companion repository for the blog series: [State of .NET AI Agents in 2026](https://dev.to/bspann/series/state-of-net-ai-agents-in-2026)

## What's Included

- **ASP.NET Core Web API** with Agent Framework integration
- **Sample Agents**: CustomerSupport, OrderLookup, Escalation
- **Observability**: OpenTelemetry tracing and metrics with Azure Monitor
- **Session Persistence**: Azure Table Storage implementation
- **Security**: Managed Identity, rate limiting, input validation
- **Cost Management**: Token budgets and cost tracking
- **Infrastructure as Code**: Bicep templates for Azure deployment
- **CI/CD**: GitHub Actions workflow

## Prerequisites

- [.NET 8 SDK](https://dotnet.microsoft.com/download) or later
- [Azure CLI](https://docs.microsoft.com/cli/azure/install-azure-cli)
- [Azure subscription](https://azure.microsoft.com/free/)
- [GitHub account](https://github.com/) (for CI/CD)

## Quick Start

### Local Development

1. Clone the repository:
   ```bash
   git clone https://github.com/bspann/agent-framework-production.git
   cd agent-framework-production
   ```

2. Set up local configuration:
   ```bash
   cd src/AgentService
   cp appsettings.Development.example.json appsettings.Development.json
   # Edit appsettings.Development.json with your Azure OpenAI credentials
   ```

3. Run the application:
   ```bash
   dotnet run
   ```

4. Test the chat endpoint:
   ```bash
   curl -X POST http://localhost:5000/api/chat \
     -H "Content-Type: application/json" \
     -d '{"message": "Hello, I need help with my order"}'
   ```

### Azure Deployment

1. Login to Azure:
   ```bash
   az login
   az account set --subscription <your-subscription-id>
   ```

2. Create a resource group:
   ```bash
   az group create --name rg-agent-service --location eastus
   ```

3. Deploy infrastructure:
   ```bash
   cd infra
   az deployment group create \
     --resource-group rg-agent-service \
     --template-file main.bicep \
     --parameters environment=prod
   ```

4. Deploy the application:
   ```bash
   cd ../src/AgentService
   dotnet publish -c Release -o ./publish
   az webapp deploy --resource-group rg-agent-service \
     --name agent-service-prod \
     --src-path ./publish
   ```

## Project Structure

```
├── src/
│   └── AgentService/
│       ├── Agents/                 # Agent definitions
│       │   ├── CustomerSupportAgent.cs
│       │   ├── OrderLookupAgent.cs
│       │   └── EscalationAgent.cs
│       ├── Middleware/             # Agent middleware
│       │   ├── TelemetryMiddleware.cs
│       │   ├── CostTrackingMiddleware.cs
│       │   └── BudgetEnforcementMiddleware.cs
│       ├── Services/               # Business services
│       │   └── OrderService.cs
│       ├── Infrastructure/         # Storage, external integrations
│       │   └── AzureTableSessionStore.cs
│       └── Program.cs
├── infra/                          # Bicep templates
│   ├── main.bicep
│   ├── modules/
│   │   ├── openai.bicep
│   │   ├── appservice.bicep
│   │   ├── storage.bicep
│   │   └── monitoring.bicep
│   └── parameters/
│       ├── dev.bicepparam
│       └── prod.bicepparam
├── .github/
│   └── workflows/
│       └── deploy.yml
└── docs/
    └── architecture.md
```

## Configuration

### Required Settings

| Setting | Description |
|---------|-------------|
| `AzureOpenAI:Endpoint` | Azure OpenAI endpoint URL |
| `AzureOpenAI:DeploymentName` | Model deployment name (e.g., `gpt-4o`) |
| `ApplicationInsights:ConnectionString` | App Insights connection string |
| `ConnectionStrings:Storage` | Azure Storage connection string |

### Optional Settings

| Setting | Default | Description |
|---------|---------|-------------|
| `Budget:MaxTokensPerSession` | 50000 | Max tokens per conversation |
| `RateLimiting:TokensPerMinute` | 10 | Per-user rate limit |
| `Session:TimeoutMinutes` | 30 | Session inactivity timeout |

## API Endpoints

### POST /api/chat

Send a message to an agent.

**Request:**
```json
{
  "message": "I need help with order ORD-12345",
  "sessionId": "optional-session-id",
  "agentName": "CustomerSupport"
}
```

**Response:**
```json
{
  "sessionId": "abc-123",
  "message": "I found your order...",
  "agentName": "CustomerSupport",
  "tokensUsed": 523
}
```

### POST /api/chat/stream

Stream a response using Server-Sent Events.

### GET /health

Health check endpoint for load balancers.

## Observability

### Metrics

| Metric | Description |
|--------|-------------|
| `agent.invocations` | Total agent invocations |
| `agent.latency` | Response time in milliseconds |
| `agent.tokens` | Tokens consumed |
| `agent.errors` | Error count |
| `agent.cost.usd` | Estimated cost in USD |

### Traces

All agent invocations create distributed traces with:
- Agent name
- Session ID
- Token usage
- Tool calls
- Duration

### Recommended Alerts

- `agent.latency` p95 > 10s
- `agent.errors` rate > 5%
- `agent.cost.usd` daily > $100

## Security

- **Authentication**: Managed Identity for all Azure resources
- **Network**: VNet integration with private endpoints (optional)
- **Rate Limiting**: Per-user and global limits
- **Input Validation**: Message length and format validation

## Cost Management

The application includes:
- Per-session token budgets
- Real-time cost tracking
- Azure Monitor cost alerts

Estimated costs (GPT-4o pricing):
- ~$0.01-0.05 per conversation
- ~$50-200/month for moderate usage

## Contributing

1. Fork the repository
2. Create a feature branch
3. Make your changes
4. Submit a pull request

## License

MIT License - see [LICENSE](LICENSE)

## Related

- [Microsoft Agent Framework Documentation](https://learn.microsoft.com/en-us/dotnet/ai/agents)
- [Azure AI Foundry](https://azure.microsoft.com/products/ai-foundry/)
- [Blog Series: State of .NET AI Agents in 2026](https://dev.to/bspann/series/state-of-net-ai-agents-in-2026)
