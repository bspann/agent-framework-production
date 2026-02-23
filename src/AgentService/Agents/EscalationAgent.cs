using System.Runtime.CompilerServices;
using AgentService.Infrastructure;
using Microsoft.Extensions.AI;

namespace AgentService.Agents;

/// <summary>
/// Agent for handling escalations and creating support tickets
/// </summary>
public class EscalationAgent : IAgent
{
    private readonly IChatClient _chatClient;
    private readonly ILogger<EscalationAgent> _logger;

    public string Name => "Escalation";
    
    public string Instructions => """
        You are an escalation specialist. Your role is to:
        
        1. Acknowledge the customer's frustration empathetically
        2. Gather necessary information for the support team:
           - What issue they're experiencing
           - What they've already tried
           - Their preferred contact method
        3. Create a support ticket and provide the ticket number
        4. Set clear expectations about response times
        
        Priorities:
        - High: Payment issues, account access, urgent delivery
        - Medium: Order problems, product questions
        - Low: General feedback, feature requests
        
        Always be empathetic and professional. Never argue with the customer.
        """;

    public EscalationAgent(
        IChatClient chatClient,
        ILogger<EscalationAgent> logger)
    {
        _chatClient = chatClient;
        _logger = logger;
    }

    public async Task<AgentResponse> InvokeAsync(
        string message, 
        AgentSession? session, 
        CancellationToken ct = default)
    {
        _logger.LogInformation("Escalation processing: {MessagePreview}", 
            message.Length > 50 ? message[..50] + "..." : message);

        // Analyze sentiment and urgency
        var urgency = AnalyzeUrgency(message, session);
        
        var contextInfo = $"""
            
            [Escalation Context]
            Detected Urgency: {urgency}
            Messages in Session: {session?.Messages.Count ?? 0}
            """;

        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, Instructions + contextInfo)
        };

        if (session != null)
        {
            foreach (var msg in session.Messages.TakeLast(10))
            {
                var role = msg.Role == "user" ? ChatRole.User : ChatRole.Assistant;
                messages.Add(new ChatMessage(role, msg.Content));
            }
        }

        messages.Add(new ChatMessage(ChatRole.User, message));

        var response = await _chatClient.CompleteAsync(messages, cancellationToken: ct);
        var content = response.Choices[0].Message.Text ?? "";

        // If this looks like a ticket creation, append ticket info
        if (ShouldCreateTicket(message, session))
        {
            var ticketId = $"TKT-{DateTime.UtcNow:yyyyMMddHHmmss}-{Random.Shared.Next(1000, 9999)}";
            _logger.LogWarning("Created support ticket: {TicketId} (Urgency: {Urgency})", ticketId, urgency);
            
            content += $"\n\n📋 **Support Ticket Created**\nTicket ID: `{ticketId}`\n" +
                       $"Priority: {urgency}\n" +
                       $"Expected Response: {GetResponseTime(urgency)}";
        }

        return new AgentResponse
        {
            Content = content,
            AgentName = Name,
            Usage = new TokenUsage
            {
                InputTokens = response.Usage?.InputTokenCount ?? 0,
                OutputTokens = response.Usage?.OutputTokenCount ?? 0
            }
        };
    }

    public async IAsyncEnumerable<AgentStreamingChunk> InvokeStreamingAsync(
        string message,
        AgentSession? session,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var response = await InvokeAsync(message, session, ct);
        yield return new AgentStreamingChunk { Content = response.Content };
        yield return new AgentStreamingChunk { IsComplete = true };
    }

    private static string AnalyzeUrgency(string message, AgentSession? session)
    {
        var lowerMessage = message.ToLowerInvariant();
        var allMessages = session?.Messages.Select(m => m.Content?.ToLowerInvariant() ?? "").ToList() 
            ?? new List<string>();
        allMessages.Add(lowerMessage);
        var combined = string.Join(" ", allMessages);

        // High urgency keywords
        var highKeywords = new[] { "urgent", "emergency", "asap", "immediately", "payment", "charged", "fraud", "hacked", "locked out", "can't access" };
        if (highKeywords.Any(k => combined.Contains(k)))
            return "High";

        // Frustration indicators
        var frustrationKeywords = new[] { "frustrated", "angry", "ridiculous", "unacceptable", "worst", "terrible", "lawsuit", "bbb", "attorney" };
        if (frustrationKeywords.Any(k => combined.Contains(k)))
            return "High";

        // Medium indicators
        var mediumKeywords = new[] { "problem", "issue", "wrong", "missing", "broken", "damaged", "late", "delayed" };
        if (mediumKeywords.Any(k => combined.Contains(k)))
            return "Medium";

        return "Low";
    }

    private static bool ShouldCreateTicket(string message, AgentSession? session)
    {
        // Create ticket if explicitly requested or if conversation is long
        var lowerMessage = message.ToLowerInvariant();
        
        if (lowerMessage.Contains("ticket") || lowerMessage.Contains("escalate") || lowerMessage.Contains("manager"))
            return true;

        // If session has many messages, customer might need more help
        if (session?.Messages.Count > 6)
            return true;

        return false;
    }

    private static string GetResponseTime(string urgency) => urgency switch
    {
        "High" => "Within 1 hour",
        "Medium" => "Within 4 hours",
        _ => "Within 24 hours"
    };
}
