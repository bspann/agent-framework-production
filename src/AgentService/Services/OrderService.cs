namespace AgentService.Services;

public interface IOrderService
{
    Task<OrderInfo> GetByIdAsync(string orderId);
    Task<OrderInfo> GetLatestByEmailAsync(string email);
}

/// <summary>
/// Mock order service for demonstration
/// In production, this would connect to your actual order database
/// </summary>
public class OrderService : IOrderService
{
    private readonly ILogger<OrderService> _logger;
    
    // Mock data - replace with actual database calls
    private static readonly Dictionary<string, OrderInfo> _orders = new()
    {
        ["ORD-12345"] = new OrderInfo
        {
            OrderId = "ORD-12345",
            CustomerEmail = "alice@example.com",
            Status = "Shipped",
            Items = new[] { "Widget Pro (x2)", "Gadget Plus" },
            Total = 149.99m,
            OrderDate = DateTime.UtcNow.AddDays(-5),
            TrackingNumber = "1Z999AA10123456784",
            EstimatedDelivery = DateTime.UtcNow.AddDays(2)
        },
        ["ORD-67890"] = new OrderInfo
        {
            OrderId = "ORD-67890",
            CustomerEmail = "bob@example.com",
            Status = "Processing",
            Items = new[] { "Premium Bundle" },
            Total = 299.99m,
            OrderDate = DateTime.UtcNow.AddDays(-1),
            TrackingNumber = null,
            EstimatedDelivery = DateTime.UtcNow.AddDays(5)
        },
        ["ORD-11111"] = new OrderInfo
        {
            OrderId = "ORD-11111",
            CustomerEmail = "charlie@example.com",
            Status = "Delivered",
            Items = new[] { "Basic Kit", "Accessory Pack" },
            Total = 79.99m,
            OrderDate = DateTime.UtcNow.AddDays(-10),
            TrackingNumber = "1Z999AA10123456785",
            EstimatedDelivery = null,
            DeliveredDate = DateTime.UtcNow.AddDays(-3)
        }
    };

    private static readonly Dictionary<string, string> _emailToOrder = new()
    {
        ["alice@example.com"] = "ORD-12345",
        ["bob@example.com"] = "ORD-67890",
        ["charlie@example.com"] = "ORD-11111"
    };

    public OrderService(ILogger<OrderService> logger)
    {
        _logger = logger;
    }

    public Task<OrderInfo> GetByIdAsync(string orderId)
    {
        _logger.LogInformation("Looking up order by ID: {OrderId}", orderId);
        
        // Normalize order ID
        if (!orderId.StartsWith("ORD-", StringComparison.OrdinalIgnoreCase))
        {
            orderId = $"ORD-{orderId}";
        }
        orderId = orderId.ToUpperInvariant();

        if (_orders.TryGetValue(orderId, out var order))
        {
            return Task.FromResult(order);
        }

        throw new OrderNotFoundException(orderId);
    }

    public Task<OrderInfo> GetLatestByEmailAsync(string email)
    {
        _logger.LogInformation("Looking up order by email: {Email}", email);
        
        email = email.ToLowerInvariant();

        if (_emailToOrder.TryGetValue(email, out var orderId))
        {
            return GetByIdAsync(orderId);
        }

        throw new OrderNotFoundException($"No orders found for {email}");
    }
}

public class OrderInfo
{
    public string OrderId { get; set; } = default!;
    public string CustomerEmail { get; set; } = default!;
    public string Status { get; set; } = default!;
    public string[] Items { get; set; } = Array.Empty<string>();
    public decimal Total { get; set; }
    public DateTime OrderDate { get; set; }
    public string? TrackingNumber { get; set; }
    public DateTime? EstimatedDelivery { get; set; }
    public DateTime? DeliveredDate { get; set; }
}

public class OrderNotFoundException : Exception
{
    public OrderNotFoundException(string identifier) 
        : base($"Order not found: {identifier}")
    {
    }
}
