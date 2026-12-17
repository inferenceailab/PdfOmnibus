namespace PdfOmnibus.Html;

/// <summary>HTML PdfOmnibus can't lay out: a layout mode it doesn't do, or an image it can't read.</summary>
public sealed class HtmlException : Exception
{
    /// <summary>An exception without a message.</summary>
    public HtmlException()
    {
    }

    /// <summary>An exception with a message.</summary>
    /// <param name="message">What can't be laid out, and where.</param>
    public HtmlException(string message)
        : base(message)
    {
    }

    /// <summary>An exception with a message and its cause.</summary>
    /// <param name="message">What can't be laid out, and where.</param>
    /// <param name="innerException">The cause.</param>
    public HtmlException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
