namespace DocLens.Core.Chat;

/// <summary>Receives the sources retrieved for a question when the answer stream starts.</summary>
public delegate void SourcesAvailableHandler(IReadOnlyList<Citation> sources);
