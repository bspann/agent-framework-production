using System.Text.Json;
using Azure;
using Azure.Data.Tables;

namespace AgentService.Infrastructure;

/// <summary>
/// Azure Table Storage session store implementation
/// </summary>
public class AzureTableSessionStore : ISessionStore
{
    private readonly TableClient _tableClient;
    private readonly ILogger<AzureTableSessionStore> _logger;

    public AzureTableSessionStore(
        TableServiceClient tableServiceClient,
        ILogger<AzureTableSessionStore> logger)
    {
        _tableClient = tableServiceClient.GetTableClient("agentsessions");
        _tableClient.CreateIfNotExists();
        _logger = logger;
    }

    public async Task<AgentSession?> GetAsync(string sessionId, CancellationToken ct = default)
    {
        try
        {
            var response = await _tableClient.GetEntityAsync<SessionEntity>(
                partitionKey: "sessions",
                rowKey: sessionId,
                cancellationToken: ct);
            
            _logger.LogDebug("Retrieved session {SessionId}", sessionId);
            return Deserialize(response.Value);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            _logger.LogDebug("Session not found: {SessionId}", sessionId);
            return null;
        }
    }

    public async Task SaveAsync(AgentSession session, CancellationToken ct = default)
    {
        var entity = new SessionEntity
        {
            PartitionKey = "sessions",
            RowKey = session.Id,
            Data = JsonSerializer.Serialize(session),
            LastModified = DateTimeOffset.UtcNow,
            MessageCount = session.Messages.Count,
            TotalTokens = session.TotalTokensUsed
        };
        
        await _tableClient.UpsertEntityAsync(entity, cancellationToken: ct);
        
        _logger.LogDebug("Saved session {SessionId} with {MessageCount} messages",
            session.Id, session.Messages.Count);
    }

    public async Task DeleteAsync(string sessionId, CancellationToken ct = default)
    {
        try
        {
            await _tableClient.DeleteEntityAsync("sessions", sessionId, cancellationToken: ct);
            _logger.LogDebug("Deleted session {SessionId}", sessionId);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            // Already deleted, that's fine
        }
    }

    public async Task<int> DeleteOlderThanAsync(DateTimeOffset cutoff, CancellationToken ct = default)
    {
        var deleted = 0;
        
        // Query for old sessions
        var filter = $"PartitionKey eq 'sessions' and LastModified lt datetime'{cutoff:O}'";
        
        await foreach (var entity in _tableClient.QueryAsync<SessionEntity>(filter, cancellationToken: ct))
        {
            try
            {
                await _tableClient.DeleteEntityAsync(entity.PartitionKey, entity.RowKey, cancellationToken: ct);
                deleted++;
            }
            catch (RequestFailedException)
            {
                // Ignore deletion errors
            }
        }
        
        _logger.LogInformation("Deleted {Count} expired sessions older than {Cutoff}", deleted, cutoff);
        return deleted;
    }

    private static AgentSession Deserialize(SessionEntity entity)
    {
        return JsonSerializer.Deserialize<AgentSession>(entity.Data)!;
    }
}

/// <summary>
/// Table entity for storing sessions
/// </summary>
public class SessionEntity : ITableEntity
{
    public string PartitionKey { get; set; } = default!;
    public string RowKey { get; set; } = default!;
    public DateTimeOffset? Timestamp { get; set; }
    public ETag ETag { get; set; }
    
    public string Data { get; set; } = default!;
    public DateTimeOffset LastModified { get; set; }
    public int MessageCount { get; set; }
    public int TotalTokens { get; set; }
}
