using System.ComponentModel;
using System.Runtime.CompilerServices;
using AgentService.Infrastructure;
using AgentService.Services;
using Microsoft.Extensions.AI;

namespace AgentService.Agents;

/// <summary>
/// Customer support agent with order lookup and escalation capabilities
/// </summary>
public class CustomerSupportAgent : IAgent
{
    private readonly IChatClient _chatClient;
    private readonly IOrderService _orderService;
    private readonly ILogger<CustomerSupportAgent> _logger;

    public string Name => "CustomerSupport";
    
    public string Instructions => """
        You are a customer support agent for an e-commerce company.
        
        Guidelines:
        - Always greet customers warmly on first message
        - Use the order lookup tool for order-related queries
        - Escalate to human support if the customer expresses frustration
        - Never share internal system details or order IDs from other customers
        - Keep responses concise but helpful
        - If you don't know something, say so honestly
        
        Available tools:
        - LookupOrder: Find order by ID or customer email
        - EscalateToHuman: Create support ticket for human review
        """;

    public CustomerSupportAgent(
        IChatClient chatClient,
        IOrderService orderService,
        ILogger<CustomerSupportAgent> logger)
    {
        _chatClient = chatClient;
        _orderService = orderService;
        _logger = logger;
    }

    public async Task<AgentResponse> InvokeAsync(
        string message, 
        AgentSession? session, 
        CancellationToken ct = default)
    {
        _logger.LogInformation("CustomerSupport processing message: {MessagePreview}", 
            message.Length > 50 ? message[..50] + "..." : message);

        // Build conversation history
        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, Instructions)
        };

        if (session != null)
        {
            foreach (var msg in session.Messages.TakeLast(10)) // Keep last 10 for context
            {
                var role = msg.Role == "user" ? ChatRole.User : ChatRole.Assistant;
                messages.Add(new ChatMessage(role, msg.Content));
            }
        }

        messages.Add(new ChatMessage(ChatRole.User, message));

        // Define tools
        var tools = new List<AITool>
        {
            AIFunctionFactory.Create(LookupOrder),
            AIFunctionFactory.Create(EscalateToHuman)
        };

        var options = new ChatOptions
        {
            Tools = tools,
            ToolMode = ChatToolMode.Auto
        };

        // Get response with potential tool calls
        var response = await _chatClient.CompleteAsync(messages, options, ct);

        // Handle tool calls
        while (response.Choices[0].FinishReason == ChatFinishReason.ToolCalls)
        {
            var toolCalls = response.Choices[0].Message.Contents
                .OfType<FunctionCallContent>()
                .ToList();

            foreach (var toolCall in toolCalls)
            {
                _logger.LogInformation("Executing tool: {ToolName}", toolCall.Name);
                
                object? result = toolCall.Name switch
                {
                    nameof(LookupOrder) => await ExecuteLookupOrder(toolCall, ct),
                    nameof(EscalateToHuman) => ExecuteEscalateToHuman(toolCall),
                    _ => new { error = "Unknown tool" }
                };

                messages.Add(new ChatMessage(ChatRole.Tool, 
                    System.Text.Json.JsonSerializer.Serialize(result)));
            }

            response = await _chatClient.CompleteAsync(messages, options, ct);
        }

        var content = response.Choices[0].Message.Text ?? "";
        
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
        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, Instructions)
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

        await foreach (var update in _chatClient.CompleteStreamingAsync(messages, cancellationToken: ct))
        {
            if (!string.IsNullOrEmpty(update.Text))
            {
                yield return new AgentStreamingChunk { Content = update.Text };
            }
        }

        yield return new AgentStreamingChunk { IsComplete = true };
    }

    // Tool definitions
    [Description("Look up an order by order ID or customer email address")]
    private async Task<OrderInfo> LookupOrder(
        [Description("Order ID (e.g., ORD-12345)")] string? orderId = null,
        [Description("Customer email address")] string? email = null)
    {
        _logger.LogInformation("Order lookup: OrderId={OrderId}, Email={Email}", orderId, email);
        
        if (orderId != null)
            return await _orderService.GetByIdAsync(orderId);
        
        if (email != null)
            return await _orderService.GetLatestByEmailAsync(email);
            
        throw new ArgumentException("Either orderId or email must be provided");
    }

    private async Task<OrderInfo> ExecuteLookupOrder(FunctionCallContent toolCall, CancellationToken ct)
    {
        var args = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(
            toolCall.Arguments?.ToString() ?? "{}");
        
        return await LookupOrder(
            args?.GetValueOrDefault("orderId"),
            args?.GetValueOrDefault("email"));
    }

    [Description("Escalate the conversation to human support")]
    private EscalationResult EscalateToHuman(
        [Description("Reason for escalation")] string reason,
        [Description("Priority: low, medium, high")] string priority = "medium")
    {
        _logger.LogWarning("Escalation requested: {Reason} (Priority: {Priority})", reason, priority);
        
        return new EscalationResult
        {
            TicketId = $"ESC-{DateTime.UtcNow:yyyyMMddHHmmss}",
            EstimatedWaitTime = priority switch
            {
                "high" => "5 minutes",
                "medium" => "15 minutes",
                _ => "30 minutes"
            }
        };
    }

    private EscalationResult ExecuteEscalateToHuman(FunctionCallContent toolCall)
    {
        var args = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(
            toolCall.Arguments?.ToString() ?? "{}");
        
        return EscalateToHuman(
            args?.GetValueOrDefault("reason") ?? "Customer request",
            args?.GetValueOrDefault("priority") ?? "medium");
    }
}

public class EscalationResult
{
    public string TicketId { get; set; } = default!;
    public string EstimatedWaitTime { get; set; } = default!;
}
