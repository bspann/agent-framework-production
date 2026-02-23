using System.Diagnostics;
using System.Diagnostics.Metrics;
using AgentService.Infrastructure;

namespace AgentService.Middleware;

/// <summary>
/// Middleware for capturing agent telemetry via OpenTelemetry
/// </summary>
public class TelemetryMiddleware : IAgentMiddleware
{
    private static readonly ActivitySource ActivitySource = new("AgentService.Telemetry");
    private static readonly Meter Meter = new("AgentService.Metrics");
    
    private static readonly Counter<long> InvocationCounter = 
        Meter.CreateCounter<long>("agent.invocations", description: "Total agent invocations");
    
    private static readonly Histogram<double> LatencyHistogram = 
        Meter.CreateHistogram<double>("agent.latency", "ms", "Agent response latency");
    
    private static readonly Counter<long> TokenCounter = 
        Meter.CreateCounter<long>("agent.tokens", description: "Total tokens used");
    
    private static readonly Counter<long> ErrorCounter = 
        Meter.CreateCounter<long>("agent.errors", description: "Agent errors");

    private readonly ILogger<TelemetryMiddleware> _logger;

    public TelemetryMiddleware(ILogger<TelemetryMiddleware> logger)
    {
        _logger = logger;
    }

    public async Task<AgentResponse> InvokeAsync(AgentRequest request, AgentDelegate next)
    {
        using var activity = ActivitySource.StartActivity("agent.invoke", ActivityKind.Internal);
        
        var agentName = request.Agent.Name;
        var sessionId = request.Session?.Id ?? "none";
        
        // Set trace attributes
        activity?.SetTag("agent.name", agentName);
        activity?.SetTag("session.id", sessionId);
        activity?.SetTag("message.length", request.Message.Length);
        
        // Increment invocation counter
        InvocationCounter.Add(1, new KeyValuePair<string, object?>("agent", agentName));
        
        var sw = Stopwatch.StartNew();
        
        try
        {
            var response = await next(request);
            
            sw.Stop();
            
            // Record success metrics
            activity?.SetTag("response.status", "success");
            activity?.SetTag("tokens.prompt", response.Usage?.InputTokens);
            activity?.SetTag("tokens.completion", response.Usage?.OutputTokens);
            activity?.SetTag("tokens.total", response.Usage?.TotalTokens);
            activity?.SetTag("duration.ms", sw.ElapsedMilliseconds);
            
            LatencyHistogram.Record(sw.ElapsedMilliseconds, 
                new KeyValuePair<string, object?>("agent", agentName),
                new KeyValuePair<string, object?>("status", "success"));
            
            if (response.Usage?.TotalTokens > 0)
            {
                TokenCounter.Add(response.Usage.TotalTokens,
                    new KeyValuePair<string, object?>("agent", agentName));
            }
            
            _logger.LogInformation(
                "Agent {Agent} responded in {Duration}ms using {Tokens} tokens (Session: {Session})",
                agentName, sw.ElapsedMilliseconds, response.Usage?.TotalTokens, sessionId);
            
            return response;
        }
        catch (Exception ex)
        {
            sw.Stop();
            
            // Record error metrics
            activity?.SetTag("response.status", "error");
            activity?.SetTag("error.type", ex.GetType().Name);
            activity?.SetTag("error.message", ex.Message);
            
            ErrorCounter.Add(1,
                new KeyValuePair<string, object?>("agent", agentName),
                new KeyValuePair<string, object?>("error.type", ex.GetType().Name));
            
            LatencyHistogram.Record(sw.ElapsedMilliseconds,
                new KeyValuePair<string, object?>("agent", agentName),
                new KeyValuePair<string, object?>("status", "error"));
            
            _logger.LogError(ex, 
                "Agent {Agent} failed after {Duration}ms: {Error} (Session: {Session})",
                agentName, sw.ElapsedMilliseconds, ex.Message, sessionId);
            
            throw;
        }
    }
}
