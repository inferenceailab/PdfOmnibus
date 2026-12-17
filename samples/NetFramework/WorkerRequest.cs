using System.Text.Json;
using System.Text.Json.Serialization;

namespace PdfWorker;

/// <summary>What the worker is asked to write: documents, in order. Relative paths resolve against its current directory.</summary>
internal sealed record WorkerRequest(List<DocumentRequest> Documents)
{
    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, // a misspelled property is an error, not left out
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Reads a request and checks every document in it, so a wrong one stops the request before anything is written.</summary>
    /// <exception cref="RequestException">The request isn't JSON, or a document in it is incomplete.</exception>
    public static WorkerRequest Parse(string json)
    {
        WorkerRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<WorkerRequest>(json, Json);
        }
        catch (JsonException e)
        {
            throw new RequestException($"The request isn't what PdfWorker reads: {e.Message}");
        }

        if (request?.Documents is not { Count: > 0 } documents)
        {
            throw new RequestException("The request has no documents.");
        }

        for (int i = 0; i < documents.Count; i++)
        {
            documents[i].Check($"Document {i + 1}");
        }

        return request;
    }
}

/// <summary>
/// One document: <c>html</c> or <c>fo</c> from a file (<c>input</c>) or text (<c>text</c>), XSL-FO also as XML with an
/// XSLT <c>stylesheet</c>; or <c>merge</c>, the pages of PDF files (<c>inputs</c>) one after the other.
/// </summary>
internal sealed record DocumentRequest(
    string? Kind,
    string? Output,
    string? Input = null,
    string? Text = null,
    string? Stylesheet = null,
    string? BaseDirectory = null,
    List<string>? Inputs = null)
{
    public void Check(string what)
    {
        string kind = Kind switch
        {
            "html" or "fo" or "merge" => Kind,
            null => throw new RequestException($"{what} has no kind: html, fo or merge."),
            _ => throw new RequestException($"{what}: kind \"{Kind}\" isn't html, fo or merge."),
        };
        string name = $"{what} ({kind})";
        if (string.IsNullOrWhiteSpace(Output))
        {
            throw new RequestException($"{name} has no output.");
        }

        if (kind == "merge")
        {
            if (Inputs is not { Count: > 0 } || Inputs.Any(string.IsNullOrWhiteSpace))
            {
                throw new RequestException($"{name} needs inputs: the PDF files to merge.");
            }

            if (Input is not null || Text is not null || Stylesheet is not null)
            {
                throw new RequestException($"{name} takes inputs, not input, text or stylesheet.");
            }

            return;
        }

        if ((Input is null) == (Text is null))
        {
            throw new RequestException($"{name} needs either input (a file) or text, not both.");
        }

        if (Inputs is not null || (kind == "html" && Stylesheet is not null))
        {
            throw new RequestException($"{name} takes {(kind == "html" ? "no stylesheet and " : "")}no inputs.");
        }
    }
}

/// <summary>A document written: its full path, its page count and what the formatter warned about.</summary>
internal sealed record DocumentResult(string Output, int Pages, List<string> Warnings);

/// <summary>What the worker answers on standard output when every document is written.</summary>
internal sealed record WorkerResponse(List<DocumentResult> Documents);

/// <summary>The request is wrong: exit code 2.</summary>
internal sealed class RequestException(string message) : Exception(message);
