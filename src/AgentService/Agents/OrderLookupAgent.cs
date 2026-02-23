using System.Runtime.CompilerServices;
using AgentService.Infrastructure;
using AgentService.Services;
using Microsoft.Extensions.AI;

namespace AgentService.Agents;

/// <summary>
/// Specialized agent for order lookups and tracking
/// </summary>
public class OrderLookupAgent : IAgent
{
    private readonly IChatClient _chatClient;
    private readonly IOrderService _orderService;
    private readonly ILogger<OrderLookupAgent> _logger;

    public string Name => "OrderLookup";
    
    public string Instructions => """
        You are an order lookup specialist. Your sole purpose is to help customers 
        find and understand their order status.
        
        When a customer provides an order ID or email:
        1. Look up the order immediately
        2. Provide clear status information
        3. Include tracking links if available
        4. Explain any delays honestly
        
        If the order cannot be found:
        - Ask for verification of the order ID/email
        - Suggest checking spam folder for confirmation emails
        - Offer to connect with customer support
        
        Keep responses factual and focused on order information.
        """;

    public OrderLookupAgent(
        IChatClient chatClient,
        IOrderService orderService,
        ILogger<OrderLookupAgent> logger)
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
        _logger.LogInformation("OrderLookup processing: {MessagePreview}", 
            message.Length > 50 ? message[..50] + "..." : message);

        // Try to extract order ID from message
        var orderId = ExtractOrderId(message);
        var email = ExtractEmail(message);

        string orderContext = "";
        
        if (orderId != null || email != null)
        {
            try
            {
                var order = orderId != null 
                    ? await _orderService.GetByIdAsync(orderId)
                    : await _orderService.GetLatestByEmailAsync(email!);
                
                orderContext = $"""
                    
                    [Order Found]
                    Order ID: {order.OrderId}
                    Status: {order.Status}
                    Items: {string.Join(", ", order.Items)}
                    Total: ${order.Total:F2}
                    Ordered: {order.OrderDate:MMM dd, yyyy}
                    {(order.TrackingNumber != null ? $"Tracking: {order.TrackingNumber}" : "")}
                    {(order.EstimatedDelivery != null ? $"Estimated Delivery: {order.EstimatedDelivery:MMM dd, yyyy}" : "")}
                    """;
            }
            catch (OrderNotFoundException)
            {
                orderContext = "\n[Order not found in system]";
            }
        }

        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, Instructions + orderContext)
        };

        if (session != null)
        {
            foreach (var msg in session.Messages.TakeLast(6))
            {
                var role = msg.Role == "user" ? ChatRole.User : ChatRole.Assistant;
                messages.Add(new ChatMessage(role, msg.Content));
            }
        }

        messages.Add(new ChatMessage(ChatRole.User, message));

        var response = await _chatClient.CompleteAsync(messages, cancellationToken: ct);
        
        return new AgentResponse
        {
            Content = response.Choices[0].Message.Text ?? "",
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
        // For simplicity, fall back to non-streaming for order lookup
        var response = await InvokeAsync(message, session, ct);
        yield return new AgentStreamingChunk { Content = response.Content };
        yield return new AgentStreamingChunk { IsComplete = true };
    }

    private static string? ExtractOrderId(string message)
    {
        // Match patterns like ORD-12345, #12345, order 12345
        var patterns = new[]
        {
            @"ORD-(\d+)",
            @"#(\d{5,})",
            @"order\s*#?\s*(\d{5,})",
            @"order\s+id\s*:?\s*(\d+)"
        };

        foreach (var pattern in patterns)
        {
            var match = System.Text.RegularExpressions.Regex.Match(
                message, pattern, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            
            if (match.Success)
            {
                var id = match.Groups[1].Value;
                return pattern.Contains("ORD") ? $"ORD-{id}" : $"ORD-{id}";
            }
        }

        return null;
    }

    private static string? ExtractEmail(string message)
    {
        var match = System.Text.RegularExpressions.Regex.Match(
            message, @"[\w\.-]+@[\w\.-]+\.\w+");
        
        return match.Success ? match.Value : null;
    }
}
