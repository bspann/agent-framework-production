namespace AgentService.Infrastructure;

/// <summary>
/// Represents an agent session with conversation history
/// </summary>
public class AgentSession
{
    public string Id { get; set; } = default!;
    public List<ChatMessage> Messages { get; set; } = new();
    public int TotalTokensUsed { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastActivityAt { get; set; } = DateTimeOffset.UtcNow;
    public Dictionary<string, object> Metadata { get; set; } = new();
}

public class ChatMessage
{
    public string Role { get; set; } = default!;
    public string? Content { get; set; }
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Agent response from invocation
/// </summary>
public class AgentResponse
{
    public string Content { get; set; } = default!;
    public string AgentName { get; set; } = default!;
    public TokenUsage? Usage { get; set; }
    public List<ToolCall>? ToolCalls { get; set; }
    public AgentResponseStatus Status { get; set; } = AgentResponseStatus.Success;
}

public class TokenUsage
{
    public int InputTokens { get; set; }
    public int OutputTokens { get; set; }
    public int TotalTokens => InputTokens + OutputTokens;
}

public class ToolCall
{
    public string Name { get; set; } = default!;
    public string Arguments { get; set; } = default!;
}

public enum AgentResponseStatus
{
    Success,
    Error,
    BudgetExceeded
}

/// <summary>
/// Streaming chunk from agent
/// </summary>
public class AgentStreamingChunk
{
    public string? Content { get; set; }
    public bool IsComplete { get; set; }
}

/// <summary>
/// Request to an agent
/// </summary>
public class AgentRequest
{
    public IAgent Agent { get; set; } = default!;
    public string Message { get; set; } = default!;
    public AgentSession? Session { get; set; }
}

/// <summary>
/// Agent interface
/// </summary>
public interface IAgent
{
    string Name { get; }
    string Instructions { get; }
    Task<AgentResponse> InvokeAsync(string message, AgentSession? session, CancellationToken ct = default);
    IAsyncEnumerable<AgentStreamingChunk> InvokeStreamingAsync(string message, AgentSession? session, CancellationToken ct = default);
}

/// <summary>
/// Session store interface
/// </summary>
public interface ISessionStore
{
    Task<AgentSession?> GetAsync(string sessionId, CancellationToken ct = default);
    Task SaveAsync(AgentSession session, CancellationToken ct = default);
    Task DeleteAsync(string sessionId, CancellationToken ct = default);
    Task<int> DeleteOlderThanAsync(DateTimeOffset cutoff, CancellationToken ct = default);
}

/// <summary>
/// Agent middleware delegate
/// </summary>
public delegate Task<AgentResponse> AgentDelegate(AgentRequest request);

/// <summary>
/// Agent middleware interface
/// </summary>
public interface IAgentMiddleware
{
    Task<AgentResponse> InvokeAsync(AgentRequest request, AgentDelegate next);
}

/// <summary>
/// Agent runtime interface
/// </summary>
public interface IAgentRuntime
{
    void RegisterAgent(IAgent agent);
    void UseMiddleware(IAgentMiddleware middleware);
    Task<AgentSession> GetOrCreateSessionAsync(string sessionId, CancellationToken ct = default);
    Task<AgentResponse> InvokeAgentAsync(string agentName, string message, AgentSession session, CancellationToken ct = default);
    IAsyncEnumerable<AgentStreamingChunk> InvokeAgentStreamingAsync(string agentName, string message, AgentSession session, CancellationToken ct = default);
}

/// <summary>
/// Agent runtime implementation
/// </summary>
public class AgentRuntime : IAgentRuntime
{
    private readonly Dictionary<string, IAgent> _agents = new();
    private readonly List<IAgentMiddleware> _middleware = new();
    private readonly ISessionStore _sessionStore;
    private readonly ILogger<AgentRuntime> _logger;

    public AgentRuntime(ISessionStore sessionStore, ILogger<AgentRuntime> logger)
    {
        _sessionStore = sessionStore;
        _logger = logger;
    }

    public void RegisterAgent(IAgent agent)
    {
        _agents[agent.Name] = agent;
        _logger.LogInformation("Registered agent: {AgentName}", agent.Name);
    }

    public void UseMiddleware(IAgentMiddleware middleware)
    {
        _middleware.Add(middleware);
    }

    public async Task<AgentSession> GetOrCreateSessionAsync(string sessionId, CancellationToken ct = default)
    {
        var session = await _sessionStore.GetAsync(sessionId, ct);
        
        if (session == null)
        {
            session = new AgentSession
            {
                Id = sessionId,
                CreatedAt = DateTimeOffset.UtcNow
            };
            await _sessionStore.SaveAsync(session, ct);
            _logger.LogDebug("Created new session: {SessionId}", sessionId);
        }
        
        return session;
    }

    public async Task<AgentResponse> InvokeAgentAsync(
        string agentName, 
        string message, 
        AgentSession session, 
        CancellationToken ct = default)
    {
        if (!_agents.TryGetValue(agentName, out var agent))
        {
            throw new ArgumentException($"Agent not found: {agentName}");
        }

        var request = new AgentRequest
        {
            Agent = agent,
            Message = message,
            Session = session
        };

        // Build middleware pipeline
        AgentDelegate pipeline = async req =>
        {
            var response = await req.Agent.InvokeAsync(req.Message, req.Session, ct);
            return response;
        };

        // Wrap with middleware (in reverse order)
        for (int i = _middleware.Count - 1; i >= 0; i--)
        {
            var middleware = _middleware[i];
            var next = pipeline;
            pipeline = req => middleware.InvokeAsync(req, next);
        }

        var result = await pipeline(request);
        
        // Update session
        session.Messages.Add(new ChatMessage { Role = "user", Content = message });
        session.Messages.Add(new ChatMessage { Role = "assistant", Content = result.Content });
        session.LastActivityAt = DateTimeOffset.UtcNow;
        
        if (result.Usage != null)
        {
            session.TotalTokensUsed += result.Usage.TotalTokens;
        }
        
        await _sessionStore.SaveAsync(session, ct);
        
        return result;
    }

    public async IAsyncEnumerable<AgentStreamingChunk> InvokeAgentStreamingAsync(
        string agentName,
        string message,
        AgentSession session,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        if (!_agents.TryGetValue(agentName, out var agent))
        {
            throw new ArgumentException($"Agent not found: {agentName}");
        }

        session.Messages.Add(new ChatMessage { Role = "user", Content = message });
        
        var fullResponse = new System.Text.StringBuilder();
        
        await foreach (var chunk in agent.InvokeStreamingAsync(message, session, ct))
        {
            if (chunk.Content != null)
            {
                fullResponse.Append(chunk.Content);
            }
            yield return chunk;
        }
        
        session.Messages.Add(new ChatMessage { Role = "assistant", Content = fullResponse.ToString() });
        session.LastActivityAt = DateTimeOffset.UtcNow;
        await _sessionStore.SaveAsync(session, ct);
    }
}

/// <summary>
/// In-memory session store for local development
/// </summary>
public class InMemorySessionStore : ISessionStore
{
    private readonly Dictionary<string, AgentSession> _sessions = new();

    public Task<AgentSession?> GetAsync(string sessionId, CancellationToken ct = default)
    {
        _sessions.TryGetValue(sessionId, out var session);
        return Task.FromResult(session);
    }

    public Task SaveAsync(AgentSession session, CancellationToken ct = default)
    {
        _sessions[session.Id] = session;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string sessionId, CancellationToken ct = default)
    {
        _sessions.Remove(sessionId);
        return Task.CompletedTask;
    }

    public Task<int> DeleteOlderThanAsync(DateTimeOffset cutoff, CancellationToken ct = default)
    {
        var toDelete = _sessions.Where(kvp => kvp.Value.LastActivityAt < cutoff).Select(kvp => kvp.Key).ToList();
        foreach (var key in toDelete)
        {
            _sessions.Remove(key);
        }
        return Task.FromResult(toDelete.Count);
    }
}
