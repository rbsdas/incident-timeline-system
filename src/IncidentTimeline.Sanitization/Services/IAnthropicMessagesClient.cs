namespace IncidentTimeline.Sanitization.Services;

/// <summary>
/// Thin seam over the Anthropic SDK's message-creation call, isolated so
/// <see cref="AnthropicIncidentAIService"/> can be unit tested without a
/// real network call. See CLAUDE.md's Testing Rules for the convention.
/// </summary>
public interface IAnthropicMessagesClient
{
    /// <summary>
    /// Sends a structured-output request and returns the raw JSON text of the
    /// response. Throws on any SDK/HTTP failure — the caller maps that to
    /// AIMode.Unavailable.
    /// </summary>
    Task<string> CreateStructuredJsonAsync(
        string systemPrompt,
        string userPrompt,
        string jsonSchema,
        string model,
        int maxTokens,
        TimeSpan timeout,
        CancellationToken cancellationToken);
}
