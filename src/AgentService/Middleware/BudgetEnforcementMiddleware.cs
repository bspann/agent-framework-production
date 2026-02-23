using AgentService.Infrastructure;

namespace AgentService.Middleware;

/// <summary>
/// Middleware for enforcing per-session token budgets
/// </summary>
public class BudgetEnforcementMiddleware : IAgentMiddleware
{
    private readonly ILogger<BudgetEnforcementMiddleware> _logger;
    private readonly int _maxTokensPerSession;

    public BudgetEnforcementMiddleware(
        ILogger<BudgetEnforcementMiddleware> logger,
        IConfiguration configuration)
    {
        _logger = logger;
        _maxTokensPerSession = configuration.GetValue<int>("Budget:MaxTokensPerSession", 50000);
    }

    public async Task<AgentResponse> InvokeAsync(AgentRequest request, AgentDelegate next)
    {
        var session = request.Session;
        
        // Check if session has exceeded budget
        if (session != null && session.TotalTokensUsed >= _maxTokensPerSession)
        {
            _logger.LogWarning(
                "Session {SessionId} exceeded token budget: {Used}/{Max}",
                session.Id, session.TotalTokensUsed, _maxTokensPerSession);
            
            return new AgentResponse
            {
                Content = "I apologize, but this conversation has reached its token limit. " +
                          "To continue, please start a new conversation. " +
                          "If you have an ongoing issue, I can create a support ticket before we end.",
                AgentName = request.Agent.Name,
                Status = AgentResponseStatus.BudgetExceeded,
                Usage = new TokenUsage { InputTokens = 0, OutputTokens = 0 }
            };
        }
        
        // Check if we're approaching the limit
        if (session != null && session.TotalTokensUsed >= _maxTokensPerSession * 0.8)
        {
            _logger.LogInformation(
                "Session {SessionId} approaching token limit: {Used}/{Max} (80%)",
                session.Id, session.TotalTokensUsed, _maxTokensPerSession);
        }
        
        return await next(request);
    }
}
