using System.Threading.RateLimiting;
using AgentService.Agents;
using AgentService.Infrastructure;
using AgentService.Middleware;
using AgentService.Services;
using Azure.AI.Inference;
using Azure.Data.Tables;
using Azure.Identity;
using Azure.Monitor.OpenTelemetry.Exporter;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.AI;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

var builder = WebApplication.CreateBuilder(args);

// ============================================
// Azure OpenAI Chat Client
// ============================================
builder.Services.AddSingleton<IChatClient>(sp =>
{
    var config = sp.GetRequiredService<IConfiguration>();
    var endpoint = config["AzureOpenAI:Endpoint"] 
        ?? throw new InvalidOperationException("AzureOpenAI:Endpoint not configured");
    var deploymentName = config["AzureOpenAI:DeploymentName"] 
        ?? throw new InvalidOperationException("AzureOpenAI:DeploymentName not configured");
    
    return new ChatCompletionsClient(
        new Uri(endpoint),
        new DefaultAzureCredential()
    ).AsChatClient(deploymentName);
});

// ============================================
// Services
// ============================================
builder.Services.AddSingleton<IOrderService, OrderService>();

// ============================================
// Session Storage
// ============================================
builder.Services.AddSingleton<TableServiceClient>(sp =>
{
    var config = sp.GetRequiredService<IConfiguration>();
    var connectionString = config.GetConnectionString("Storage");
    
    if (string.IsNullOrEmpty(connectionString))
    {
        // Use in-memory for local development
        return null!;
    }
    
    return new TableServiceClient(connectionString);
});

builder.Services.AddSingleton<ISessionStore>(sp =>
{
    var tableClient = sp.GetService<TableServiceClient>();
    var logger = sp.GetRequiredService<ILogger<AzureTableSessionStore>>();
    
    if (tableClient == null)
    {
        // Fall back to in-memory store for local development
        return new InMemorySessionStore();
    }
    
    return new AzureTableSessionStore(tableClient, logger);
});

// ============================================
// Agents
// ============================================
builder.Services.AddSingleton<CustomerSupportAgent>();
builder.Services.AddSingleton<OrderLookupAgent>();
builder.Services.AddSingleton<EscalationAgent>();

// Agent runtime with middleware
builder.Services.AddSingleton<IAgentRuntime>(sp =>
{
    var runtime = new AgentRuntime(
        sp.GetRequiredService<ISessionStore>(),
        sp.GetRequiredService<ILogger<AgentRuntime>>());
    
    // Register agents
    runtime.RegisterAgent(sp.GetRequiredService<CustomerSupportAgent>());
    runtime.RegisterAgent(sp.GetRequiredService<OrderLookupAgent>());
    runtime.RegisterAgent(sp.GetRequiredService<EscalationAgent>());
    
    // Add middleware
    runtime.UseMiddleware(sp.GetRequiredService<TelemetryMiddleware>());
    runtime.UseMiddleware(sp.GetRequiredService<BudgetEnforcementMiddleware>());
    runtime.UseMiddleware(sp.GetRequiredService<CostTrackingMiddleware>());
    
    return runtime;
});

// Middleware
builder.Services.AddSingleton<TelemetryMiddleware>();
builder.Services.AddSingleton<BudgetEnforcementMiddleware>();
builder.Services.AddSingleton<CostTrackingMiddleware>();

// ============================================
// OpenTelemetry
// ============================================
var appInsightsConnectionString = builder.Configuration["ApplicationInsights:ConnectionString"];

builder.Services.AddOpenTelemetry()
    .ConfigureResource(resource => resource
        .AddService("AgentService", serviceVersion: "1.0.0"))
    .WithTracing(tracing =>
    {
        tracing
            .AddSource("AgentService.Telemetry")
            .AddAspNetCoreInstrumentation()
            .AddHttpClientInstrumentation();
        
        if (!string.IsNullOrEmpty(appInsightsConnectionString))
        {
            tracing.AddAzureMonitorTraceExporter(options =>
            {
                options.ConnectionString = appInsightsConnectionString;
            });
        }
        else
        {
            tracing.AddConsoleExporter();
        }
    })
    .WithMetrics(metrics =>
    {
        metrics
            .AddMeter("AgentService.Metrics")
            .AddAspNetCoreInstrumentation();
        
        if (!string.IsNullOrEmpty(appInsightsConnectionString))
        {
            metrics.AddAzureMonitorMetricExporter(options =>
            {
                options.ConnectionString = appInsightsConnectionString;
            });
        }
        else
        {
            metrics.AddConsoleExporter();
        }
    });

// ============================================
// Rate Limiting
// ============================================
builder.Services.AddRateLimiter(options =>
{
    // Per-user rate limit
    options.AddPolicy("user-limit", context =>
    {
        var userId = context.User?.Identity?.Name 
            ?? context.Connection.RemoteIpAddress?.ToString() 
            ?? "anonymous";
        
        return RateLimitPartition.GetTokenBucketLimiter(userId, _ => new TokenBucketRateLimiterOptions
        {
            TokenLimit = 20,
            TokensPerPeriod = 10,
            ReplenishmentPeriod = TimeSpan.FromMinutes(1),
            QueueLimit = 5
        });
    });
    
    // Global rate limit
    options.AddPolicy("global-limit", _ =>
        RateLimitPartition.GetFixedWindowLimiter("global", _ => new FixedWindowRateLimiterOptions
        {
            Window = TimeSpan.FromMinutes(1),
            PermitLimit = 500
        }));
    
    options.OnRejected = async (context, token) =>
    {
        context.HttpContext.Response.StatusCode = 429;
        await context.HttpContext.Response.WriteAsJsonAsync(new
        {
            error = "Too many requests. Please try again later."
        }, token);
    };
});

// ============================================
// Health Checks
// ============================================
builder.Services.AddHealthChecks()
    .AddCheck("self", () => Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Healthy());

var app = builder.Build();

// ============================================
// Middleware Pipeline
// ============================================
app.UseRateLimiter();

// ============================================
// Endpoints
// ============================================

// Health check
app.MapHealthChecks("/health");

// Chat endpoint
app.MapPost("/api/chat", async (
    ChatRequest request,
    IAgentRuntime runtime,
    CancellationToken ct) =>
{
    // Validate input
    if (string.IsNullOrWhiteSpace(request.Message))
        return Results.BadRequest(new { error = "Message is required" });
    
    if (request.Message.Length > 10000)
        return Results.BadRequest(new { error = "Message too long (max 10,000 characters)" });
    
    if (request.SessionId != null && !Guid.TryParse(request.SessionId, out _))
        return Results.BadRequest(new { error = "Invalid session ID format" });
    
    var allowedAgents = new[] { "CustomerSupport", "OrderLookup", "Escalation" };
    if (request.AgentName != null && !allowedAgents.Contains(request.AgentName))
        return Results.BadRequest(new { error = "Unknown agent" });
    
    // Get or create session
    var sessionId = request.SessionId ?? Guid.NewGuid().ToString();
    var session = await runtime.GetOrCreateSessionAsync(sessionId, ct);
    
    // Invoke agent
    var response = await runtime.InvokeAgentAsync(
        request.AgentName ?? "CustomerSupport",
        request.Message,
        session,
        ct);
    
    return Results.Ok(new ChatResponse(
        session.Id,
        response.Content ?? "",
        response.AgentName,
        response.Usage?.TotalTokens
    ));
})
.RequireRateLimiting("user-limit")
.RequireRateLimiting("global-limit");

// Streaming endpoint
app.MapPost("/api/chat/stream", async (
    ChatRequest request,
    IAgentRuntime runtime,
    HttpContext httpContext,
    CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(request.Message))
    {
        httpContext.Response.StatusCode = 400;
        await httpContext.Response.WriteAsJsonAsync(new { error = "Message is required" }, ct);
        return;
    }
    
    var sessionId = request.SessionId ?? Guid.NewGuid().ToString();
    var session = await runtime.GetOrCreateSessionAsync(sessionId, ct);
    
    httpContext.Response.ContentType = "text/event-stream";
    httpContext.Response.Headers.CacheControl = "no-cache";
    
    // Send session ID first
    await httpContext.Response.WriteAsync($"data: {{\"sessionId\":\"{session.Id}\"}}\n\n", ct);
    await httpContext.Response.Body.FlushAsync(ct);
    
    await foreach (var chunk in runtime.InvokeAgentStreamingAsync(
        request.AgentName ?? "CustomerSupport",
        request.Message,
        session,
        ct))
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new { content = chunk.Content });
        await httpContext.Response.WriteAsync($"data: {json}\n\n", ct);
        await httpContext.Response.Body.FlushAsync(ct);
    }
    
    await httpContext.Response.WriteAsync("data: [DONE]\n\n", ct);
})
.RequireRateLimiting("user-limit");

app.Run();

// ============================================
// Request/Response Models
// ============================================
public record ChatRequest(
    string Message, 
    string? SessionId = null, 
    string? AgentName = null);

public record ChatResponse(
    string SessionId, 
    string Message, 
    string AgentName, 
    int? TokensUsed);
