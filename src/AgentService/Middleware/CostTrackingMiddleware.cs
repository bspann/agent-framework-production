using System.Diagnostics.Metrics;
using AgentService.Infrastructure;

namespace AgentService.Middleware;

/// <summary>
/// Middleware for tracking estimated costs of agent invocations
/// </summary>
public class CostTrackingMiddleware : IAgentMiddleware
{
    private static readonly Meter Meter = new("AgentService.Metrics");
    
    private static readonly Counter<double> CostCounter =
        Meter.CreateCounter<double>("agent.cost.usd", "USD", "Estimated cost in USD");

    private readonly ILogger<CostTrackingMiddleware> _logger;
    private readonly CostTrackingOptions _options;

    // Default pricing (GPT-4o as of 2024)
    // Adjust based on your actual model and pricing
    private const decimal DefaultInputCostPer1K = 0.005m;   // $5 per 1M input tokens
    private const decimal DefaultOutputCostPer1K = 0.015m;  // $15 per 1M output tokens

    public CostTrackingMiddleware(
        ILogger<CostTrackingMiddleware> logger,
        IConfiguration configuration)
    {
        _logger = logger;
        _options = configuration.GetSection("CostTracking").Get<CostTrackingOptions>() 
            ?? new CostTrackingOptions();
    }

    public async Task<AgentResponse> InvokeAsync(AgentRequest request, AgentDelegate next)
    {
        var response = await next(request);
        
        if (response.Usage != null)
        {
            var inputCost = (response.Usage.InputTokens / 1000m) * 
                (_options.InputCostPer1K ?? DefaultInputCostPer1K);
            var outputCost = (response.Usage.OutputTokens / 1000m) * 
                (_options.OutputCostPer1K ?? DefaultOutputCostPer1K);
            var totalCost = inputCost + outputCost;
            
            CostCounter.Add((double)totalCost,
                new KeyValuePair<string, object?>("agent", request.Agent.Name),
                new KeyValuePair<string, object?>("session", request.Session?.Id ?? "none"));
            
            _logger.LogDebug(
                "Agent {Agent} cost: ${Cost:F4} (Input: {InputTokens} @ ${InputCost:F4}, Output: {OutputTokens} @ ${OutputCost:F4})",
                request.Agent.Name,
                totalCost,
                response.Usage.InputTokens,
                inputCost,
                response.Usage.OutputTokens,
                outputCost);
        }
        
        return response;
    }
}

public class CostTrackingOptions
{
    public decimal? InputCostPer1K { get; set; }
    public decimal? OutputCostPer1K { get; set; }
}
