using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading.Tasks;

namespace LegacyApp
{
    /// <summary>
    /// Makes PDFs with PdfOmnibus from .NET Framework by running PdfWorker, a .NET 10 program: one process per request, the
    /// request as JSON on its standard input, the answer as JSON on its standard output. Copy this file into the
    /// application; it needs .NET Framework 4.5 or later and nothing else.
    /// </summary>
    /// <remarks>
    /// Send many documents in one request where you can: starting the worker costs more than a small document.
    /// </remarks>
    public sealed class PdfWorkerClient
    {
        private static readonly Encoding Utf8 = new UTF8Encoding(false);

        private readonly string _workerPath;
        private readonly TimeSpan _timeout;

        /// <param name="workerPath">PdfWorker.exe, published self-contained.</param>
        /// <param name="timeout">How long a request may take before the worker is stopped.</param>
        public PdfWorkerClient(string workerPath, TimeSpan timeout)
        {
            _workerPath = workerPath ?? throw new ArgumentNullException(nameof(workerPath));
            _timeout = timeout;
        }

        /// <summary>Writes the documents a request lists.</summary>
        /// <param name="request">The documents.</param>
        /// <param name="workingDirectory">What relative paths in the request resolve against; null for the current directory.</param>
        /// <returns>What the worker wrote: each document's full path, its pages and the formatter's warnings.</returns>
        /// <exception cref="PdfWorkerException">The worker didn't start, failed, or took too long.</exception>
        public WorkerAnswer Run(WorkerRequest request, string workingDirectory = null)
        {
            var serializer = new DataContractJsonSerializer(typeof(WorkerAnswer));
            using (var answer = new MemoryStream(Utf8.GetBytes(Run(ToJson(request), workingDirectory))))
            {
                return (WorkerAnswer)serializer.ReadObject(answer);
            }
        }

        /// <summary>Sends a request as JSON text and returns the worker's answer as JSON text.</summary>
        /// <inheritdoc cref="Run(WorkerRequest, string)"/>
        public string Run(string requestJson, string workingDirectory = null)
        {
            var start = new ProcessStartInfo(_workerPath, "-")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Utf8,
                StandardErrorEncoding = Utf8,
                WorkingDirectory = workingDirectory ?? Environment.CurrentDirectory,
            };

            using (var process = new Process { StartInfo = start })
            {
                try
                {
                    process.Start();
                }
                catch (Win32Exception e)
                {
                    throw new PdfWorkerException($"PdfWorker can't be started from {_workerPath}: {e.Message}", -1);
                }

                // Both outputs are read while the worker runs: reading one to its end first can leave the worker waiting
                // for room in the other's pipe, and both programs waiting for each other.
                Task<string> output = process.StandardOutput.ReadToEndAsync();
                Task<string> error = process.StandardError.ReadToEndAsync();

                // The request as UTF-8 bytes: .NET Framework has no StandardInputEncoding, and its writer would use the
                // console's code page. (The worker skips the byte order mark that writer may put first.)
                byte[] request = Utf8.GetBytes(requestJson);
                try
                {
                    process.StandardInput.BaseStream.Write(request, 0, request.Length);
                    process.StandardInput.Close();
                }
                catch (IOException)
                {
                    // The worker stopped before reading it all; its exit code and message say why.
                }

                if (!process.WaitForExit((int)Math.Min(_timeout.TotalMilliseconds, int.MaxValue)))
                {
                    try
                    {
                        process.Kill();
                    }
                    catch (InvalidOperationException)
                    {
                        // It ended in between.
                    }

                    process.WaitForExit();
                    throw new PdfWorkerException($"PdfWorker took longer than {_timeout.TotalSeconds:0.###} s and was stopped.", -1);
                }

                process.WaitForExit(); // the outputs are read to their end too
                string message = error.Result.Trim();
                if (process.ExitCode != 0)
                {
                    throw new PdfWorkerException(message.Length > 0 ? message : $"PdfWorker failed with exit code {process.ExitCode}.", process.ExitCode);
                }

                return output.Result;
            }
        }

        private static string ToJson(WorkerRequest request)
        {
            var serializer = new DataContractJsonSerializer(typeof(WorkerRequest));
            using (var json = new MemoryStream())
            {
                serializer.WriteObject(json, request);
                return Utf8.GetString(json.ToArray());
            }
        }
    }

    /// <summary>The worker failed: <see cref="Exception.Message"/> is its message.</summary>
    public sealed class PdfWorkerException : Exception
    {
        public PdfWorkerException(string message, int exitCode)
            : base(message)
        {
            ExitCode = exitCode;
        }

        /// <summary>1: a document failed (the ones before it are written); 2: the request is wrong; -1: it didn't start or took too long.</summary>
        public int ExitCode { get; }
    }

    /// <summary>The documents to write, in order.</summary>
    [DataContract]
    public sealed class WorkerRequest
    {
        [DataMember(Name = "documents")]
        public DocumentRequest[] Documents { get; set; }
    }

    /// <summary>
    /// One document: Kind "html" or "fo" from a file (Input) or text (Text), "fo" also as XML with an XSLT Stylesheet;
    /// or "merge", the pages of the PDF files in Inputs one after the other.
    /// </summary>
    [DataContract]
    public sealed class DocumentRequest
    {
        [DataMember(Name = "kind")]
        public string Kind { get; set; }

        [DataMember(Name = "output")]
        public string Output { get; set; }

        [DataMember(Name = "input", EmitDefaultValue = false)]
        public string Input { get; set; }

        [DataMember(Name = "text", EmitDefaultValue = false)]
        public string Text { get; set; }

        [DataMember(Name = "stylesheet", EmitDefaultValue = false)]
        public string Stylesheet { get; set; }

        /// <summary>What relative URLs in Text resolve against; an Input file's own folder by default.</summary>
        [DataMember(Name = "baseDirectory", EmitDefaultValue = false)]
        public string BaseDirectory { get; set; }

        [DataMember(Name = "inputs", EmitDefaultValue = false)]
        public string[] Inputs { get; set; }
    }

    /// <summary>What the worker wrote.</summary>
    [DataContract]
    public sealed class WorkerAnswer
    {
        [DataMember(Name = "documents")]
        public DocumentAnswer[] Documents { get; set; }
    }

    /// <summary>A document written: its full path, its pages and what the formatter warned about.</summary>
    [DataContract]
    public sealed class DocumentAnswer
    {
        [DataMember(Name = "output")]
        public string Output { get; set; }

        [DataMember(Name = "pages")]
        public int Pages { get; set; }

        [DataMember(Name = "warnings")]
        public string[] Warnings { get; set; }
    }
}
