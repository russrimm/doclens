using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;

namespace DocLens.Tests;

/// <summary>Deterministic bag-of-words embedding so similar texts get similar vectors.</summary>
internal sealed partial class FakeEmbeddingGenerator : IEmbeddingGenerator<string, Embedding<float>>
{
    public const int Dimensions = 64;
    public List<string> Inputs { get; } = [];
    public Exception? Failure { get; set; }
    public int? OverrideDimensions { get; set; }

    [GeneratedRegex(@"[a-z0-9]+")]
    private static partial Regex WordRegex();

    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
        IEnumerable<string> values,
        EmbeddingGenerationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        if (Failure is not null)
        {
            throw Failure;
        }

        var result = new GeneratedEmbeddings<Embedding<float>>();
        foreach (var value in values)
        {
            Inputs.Add(value);
            result.Add(new Embedding<float>(Embed(value, OverrideDimensions ?? Dimensions)));
        }

        return Task.FromResult(result);
    }

    public static float[] Embed(string text, int dimensions)
    {
        var vector = new float[dimensions];
        foreach (Match m in WordRegex().Matches(text.ToLowerInvariant()))
        {
            var hash = 17;
            foreach (var c in m.Value)
            {
                hash = unchecked(hash * 31 + c);
            }

            vector[(int)((uint)hash % (uint)dimensions)] += 1f;
        }

        var norm = MathF.Sqrt(vector.Sum(v => v * v));
        if (norm > 0)
        {
            for (var i = 0; i < vector.Length; i++)
            {
                vector[i] /= norm;
            }
        }
        else
        {
            vector[0] = 1f;
        }

        return vector;
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
}

/// <summary>Chat stub that records the history it receives and streams a canned answer in pieces.</summary>
internal sealed class FakeChatCompletionService : IChatCompletionService
{
    public ChatHistory? LastHistory { get; private set; }
    public PromptExecutionSettings? LastSettings { get; private set; }
    public int Calls { get; private set; }
    public string[] Pieces { get; set; } = ["Vacation accrues ", "monthly [1]."];

    public IReadOnlyDictionary<string, object?> Attributes { get; } = new Dictionary<string, object?>();

    public Task<IReadOnlyList<ChatMessageContent>> GetChatMessageContentsAsync(
        ChatHistory chatHistory, PromptExecutionSettings? executionSettings = null, Kernel? kernel = null, CancellationToken cancellationToken = default)
    {
        Calls++;
        LastHistory = chatHistory;
        LastSettings = executionSettings;
        IReadOnlyList<ChatMessageContent> result = [new ChatMessageContent(AuthorRole.Assistant, string.Concat(Pieces))];
        return Task.FromResult(result);
    }

    public async IAsyncEnumerable<StreamingChatMessageContent> GetStreamingChatMessageContentsAsync(
        ChatHistory chatHistory, PromptExecutionSettings? executionSettings = null, Kernel? kernel = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Calls++;
        LastHistory = chatHistory;
        LastSettings = executionSettings;
        foreach (var piece in Pieces)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return new StreamingChatMessageContent(AuthorRole.Assistant, piece);
        }
    }
}
