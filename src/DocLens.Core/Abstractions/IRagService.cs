using System.Runtime.CompilerServices;
using DocLens.Core.Chat;

namespace DocLens.Core.Abstractions;

public interface IRagService
{
    /// <summary>
    /// Answers a question from the indexed documents and streams the answer text.
    /// <paramref name="onSources"/> is invoked once, before the first token, with the excerpts sent to the model.
    /// </summary>
    IAsyncEnumerable<string> AskAsync(
        string question,
        IReadOnlyList<string>? docIds = null,
        SourcesAvailableHandler? onSources = null,
        IReadOnlyList<ConversationTurn>? history = null,
        CancellationToken cancellationToken = default);
}
