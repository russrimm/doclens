namespace DocLens.Core.Chat;

/// <summary>One completed question and answer, used only to interpret follow-up questions.</summary>
public sealed record ConversationTurn(string Question, string Answer);
