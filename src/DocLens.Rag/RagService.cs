using System.Runtime.CompilerServices;
using DocLens.Core;
using DocLens.Core.Abstractions;
using DocLens.Core.Chat;
using DocLens.Core.Configuration;
using Microsoft.Extensions.AI;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;

namespace DocLens.Rag;

/// <summary>Retrieval-augmented question answering with streamed, cited answers.</summary>
public sealed class RagService : IRagService
{
    private readonly IEmbeddingGenerator<string, Embedding<float>> _embeddings;
    private readonly IChunkStore _store;
    private readonly IDocumentCatalog _catalog;
    private readonly IChatCompletionService _chat;
    private readonly Kernel _kernel;
    private readonly ITokenCounter _tokens;
    private readonly DocumentService _documents;
    private readonly RagOptions _rag;
    private readonly PromptExecutionSettings? _settings;

    public RagService(
        IEmbeddingGenerator<string, Embedding<float>> embeddings,
        IChunkStore store,
        IDocumentCatalog catalog,
        IChatCompletionService chat,
        Kernel kernel,
        ITokenCounter tokens,
        DocumentService documents,
        RagOptions rag,
        PromptExecutionSettings? settings = null)
    {
        _embeddings = embeddings;
        _store = store;
        _catalog = catalog;
        _chat = chat;
        _kernel = kernel;
        _tokens = tokens;
        _documents = documents;
        _rag = rag;
        _settings = settings;
    }

    public async IAsyncEnumerable<string> AskAsync(
        string question,
        IReadOnlyList<string>? docIds = null,
        SourcesAvailableHandler? onSources = null,
        IReadOnlyList<ConversationTurn>? history = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(question))
        {
            throw new DocLensException("Type a question first.");
        }

        var documents = await _catalog.ListAsync(cancellationToken).ConfigureAwait(false);
        if (documents.Count == 0)
        {
            onSources?.Invoke([]);
            yield return GroundedPromptBuilder.NoAnswerMessage;
            yield break;
        }

        await _documents.EnsureIndexCompatibleAsync(cancellationToken).ConfigureAwait(false);

        // Follow-up questions: include the previous user question in the search query.
        var searchText = question.Trim();
        var previous = history?.LastOrDefault();
        if (previous is not null && !string.IsNullOrWhiteSpace(previous.Question))
        {
            searchText = previous.Question.Trim() + "\n" + searchText;
        }

        var queryVector = await _embeddings.GenerateVectorAsync(searchText, cancellationToken: cancellationToken).ConfigureAwait(false);
        var hits = await _store.SearchAsync(queryVector, Math.Max(1, _rag.TopK), docIds, cancellationToken).ConfigureAwait(false);
        var sources = GroundedPromptBuilder.SelectSources(hits, _tokens, _rag.MaxContextTokens);
        onSources?.Invoke(sources);

        if (sources.Count == 0)
        {
            yield return GroundedPromptBuilder.NoAnswerMessage;
            yield break;
        }

        var chatHistory = new ChatHistory();
        chatHistory.AddSystemMessage(GroundedPromptBuilder.SystemPrompt);

        if (history is { Count: > 0 })
        {
            foreach (var turn in history.TakeLast(Math.Max(0, _rag.HistoryTurns)))
            {
                chatHistory.AddUserMessage(turn.Question);
                chatHistory.AddAssistantMessage(turn.Answer);
            }
        }

        chatHistory.AddUserMessage(GroundedPromptBuilder.BuildUserMessage(question, sources));

        await foreach (var update in _chat
            .GetStreamingChatMessageContentsAsync(chatHistory, _settings, _kernel, cancellationToken)
            .WithCancellation(cancellationToken)
            .ConfigureAwait(false))
        {
            if (!string.IsNullOrEmpty(update.Content))
            {
                yield return update.Content;
            }
        }
    }
}
