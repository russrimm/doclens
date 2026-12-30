namespace DocLens.Core;

/// <summary>An error whose message is safe and useful to show to the user.</summary>
public class DocLensException : Exception
{
    public DocLensException(string message) : base(message) { }
    public DocLensException(string message, Exception inner) : base(message, inner) { }
}
