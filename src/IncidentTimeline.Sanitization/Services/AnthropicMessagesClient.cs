using System.Text.Json;
using Anthropic;
using Anthropic.Models.Messages;

namespace IncidentTimeline.Sanitization.Services;

/// <summary>
/// Thin adapter over the Anthropic SDK — all SDK-specific code lives here
/// only. Deliberately not unit tested (no branching logic); verify with a
/// manual smoke test against the real API before merge.
/// </summary>
public sealed class AnthropicMessagesClient(AnthropicClient client) : IAnthropicMessagesClient
{
    public async Task<string> CreateStructuredJsonAsync(
        string systemPrompt,
        string userPrompt,
        string jsonSchema,
        string model,
        int maxTokens,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var schema = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(jsonSchema)
            ?? throw new ArgumentException("jsonSchema did not deserialize to a JSON object.", nameof(jsonSchema));

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        var response = await client.Messages.Create(
            new MessageCreateParams
            {
                Model = model,
                MaxTokens = maxTokens,
                System = systemPrompt,
                Messages = [new() { Role = Role.User, Content = userPrompt }],
                // Bounded, single-shot schema-constrained transform — not open-ended reasoning —
                // so thinking is explicitly disabled rather than left to the model's default.
                Thinking = new ThinkingConfigDisabled(),
                OutputConfig = new OutputConfig
                {
                    Format = new JsonOutputFormat { Schema = schema }
                }
            },
            cancellationToken: timeoutCts.Token);

        return response.Content
            .Select(block => block.Value)
            .OfType<TextBlock>()
            .FirstOrDefault()?.Text
            ?? throw new InvalidOperationException("Anthropic response had no text content block.");
    }
}
