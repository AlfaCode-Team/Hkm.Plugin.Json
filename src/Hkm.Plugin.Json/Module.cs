using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO.Pipelines;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Config;
using AlfacodeTeam.ServicePlatform.Container;
using AlfacodeTeam.ServicePlatform.Contracts;
using Hkm.Plugin.Json.Api.Contracts;

namespace Hkm.Plugin.Json;

/// <summary>
/// <c>json.codec</c> — JSON over UTF-8 bytes, and nothing else.
/// </summary>
/// <remarks>
/// It depends on no other plugin, which is what lets the HTTP action bridge, a
/// settings adapter and a queue payload codec all share one configured JSON policy
/// instead of each reaching for <c>JsonSerializer</c> with its own options.
/// </remarks>
public sealed class Module : ModuleBase
{
    /// <inheritdoc />
    public override string Solves => "json.codec";

    /// <inheritdoc />
    public override IReadOnlyList<Type> Exposes => [typeof(IJsonCodec)];

    /// <inheritdoc />
    public override void Register(ModuleContainer container)
    {
        ArgumentNullException.ThrowIfNull(container);

        container.Bind<IJsonCodec>(_ => new SystemTextJsonCodec(), shared: true);
    }
}

/// <summary>Builds a codec from configuration.</summary>
public static class JsonFactory
{
    /// <summary>A codec whose policy comes from the compiled configuration.</summary>
    public static IJsonCodec From(ConfigRepository config)
    {
        ArgumentNullException.ThrowIfNull(config);

        return new SystemTextJsonCodec(
            maxDepth: config.Int("JSON_MAX_DEPTH", 32),
            indented: config.Bool("JSON_WRITE_INDENTED", false),
            camelCase: config.Bool("JSON_CAMEL_CASE", true));
    }
}

/// <summary>
/// The codec, over <c>System.Text.Json</c>.
/// </summary>
/// <remarks>
/// <para>
/// WRAPPED RATHER THAN REIMPLEMENTED, on purpose. A hand-written JSON parser here
/// would be slower than <see cref="Utf8JsonReader"/> — which is a vectorised,
/// heavily-fuzzed, span-based reader in the shared framework — and would be one more
/// piece of security-relevant parsing to get right. The zero-dependency rule is
/// about NuGet packages, not about declining to use the standard library.
/// </para>
/// <para>
/// WHAT THE WRAPPER IS FOR: one configured policy for the whole application, held in
/// one place, so a request body and a settings file are not quietly read under
/// different rules. <see cref="JsonSerializerOptions"/> is also expensive on first
/// use — it builds and caches a metadata plan per type — so sharing one instance is
/// the difference between paying that once and paying it per call.
/// </para>
/// </remarks>
internal sealed class SystemTextJsonCodec : IJsonCodec
{
    private readonly JsonSerializerOptions _options;
    private readonly JsonWriterOptions _writerOptions;

    public SystemTextJsonCodec(int maxDepth = 32, bool indented = false, bool camelCase = true)
    {
        _options = new JsonSerializerOptions
        {
            // A DEPTH LIMIT IS A DENIAL-OF-SERVICE CONTROL. "[[[[[..." costs the
            // attacker one byte per level and the server one stack frame, so without
            // a bound a few kilobytes of brackets is a StackOverflowException — which
            // in .NET cannot be caught and takes the process down. 32 is deeper than
            // any real document and shallower than any crash.
            MaxDepth = maxDepth,
            WriteIndented = indented,
            PropertyNamingPolicy = camelCase ? JsonNamingPolicy.CamelCase : null,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,

            // RELAXED ESCAPING, WHICH IS SAFE HERE AND WOULD NOT BE IN HTML. The
            // default encoder escapes +, <, >, & and every non-ASCII character,
            // roughly doubling the size of any non-English payload. That escaping
            // exists to make JSON safe to embed in a <script> block; JSON sent with
            // Content-Type: application/json is never parsed as HTML, so the cost
            // buys nothing. A template that interpolates JSON into a page must escape
            // it at that point — which is the template engine's job and is where the
            // context is actually known.
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,

            // Trailing commas and comments are REJECTED. They are not JSON, and a
            // server that accepts a superset of the format is a server that disagrees
            // with its own clients about what a document means.
            AllowTrailingCommas = false,
            ReadCommentHandling = JsonCommentHandling.Disallow,
        };

        _writerOptions = new JsonWriterOptions
        {
            Indented = indented,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,

            // SkipValidation false: the writer refuses to emit structurally invalid
            // JSON. It costs a little per token and turns "the client cannot parse our
            // response" into an exception on the server, where the stack says which
            // handler produced it.
            SkipValidation = false,
        };
    }

    /// <inheritdoc />
    public T? Deserialize<T>(ReadOnlySpan<byte> utf8)
    {
        var reader = new Utf8JsonReader(utf8, new JsonReaderOptions
        {
            MaxDepth = _options.MaxDepth,
            AllowTrailingCommas = false,
            CommentHandling = JsonCommentHandling.Disallow,
        });

        return JsonSerializer.Deserialize<T>(ref reader, _options);
    }

    /// <inheritdoc />
    public T? Deserialize<T>(in ReadOnlySequence<byte> utf8)
    {
        // THE SEQUENCE OVERLOAD, NOT ToArray(). A request body that spans pool
        // segments is the normal case past a few kilobytes, and Utf8JsonReader reads
        // across segments natively — so flattening first would allocate a copy of the
        // whole body to produce exactly the same result.
        var reader = new Utf8JsonReader(utf8, new JsonReaderOptions
        {
            MaxDepth = _options.MaxDepth,
            AllowTrailingCommas = false,
            CommentHandling = JsonCommentHandling.Disallow,
        });

        return JsonSerializer.Deserialize<T>(ref reader, _options);
    }

    /// <inheritdoc />
    public void Serialize<T>(IBufferWriter<byte> destination, T value)
    {
        ArgumentNullException.ThrowIfNull(destination);

        using var writer = new Utf8JsonWriter(destination, _writerOptions);
        JsonSerializer.Serialize(writer, value, _options);
    }

    /// <inheritdoc />
    public byte[] SerializeToUtf8<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, _options);

    /// <inheritdoc />
    public object? Deserialize(ReadOnlySpan<byte> utf8, Type type)
    {
        ArgumentNullException.ThrowIfNull(type);

        var reader = new Utf8JsonReader(utf8, ReaderOptions());
        return JsonSerializer.Deserialize(ref reader, type, _options);
    }

    /// <inheritdoc />
    public object? Deserialize(in ReadOnlySequence<byte> utf8, Type type)
    {
        ArgumentNullException.ThrowIfNull(type);

        var reader = new Utf8JsonReader(utf8, ReaderOptions());
        return JsonSerializer.Deserialize(ref reader, type, _options);
    }

    /// <inheritdoc />
    public async ValueTask<object?> ReadAsync(
        PipeReader source,
        Type type,
        long maxBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(type);

        while (true)
        {
            var result = await source.ReadAsync(cancellationToken).ConfigureAwait(false);
            var buffer = result.Buffer;

            if (buffer.Length > maxBytes)
            {
                source.AdvanceTo(buffer.Start, buffer.End);
                throw new JsonTooLargeException(maxBytes);
            }

            if (result.IsCompleted)
            {
                try
                {
                    return Deserialize(buffer, type);
                }
                finally
                {
                    source.AdvanceTo(buffer.End);
                }
            }

            source.AdvanceTo(buffer.Start, buffer.End);
        }
    }

    private JsonReaderOptions ReaderOptions() => new()
    {
        MaxDepth = _options.MaxDepth,
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
    };

    /// <inheritdoc />
    public async ValueTask<T?> ReadAsync<T>(PipeReader source, long maxBytes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);

        while (true)
        {
            var result = await source.ReadAsync(cancellationToken).ConfigureAwait(false);
            var buffer = result.Buffer;

            if (buffer.Length > maxBytes)
            {
                source.AdvanceTo(buffer.Start, buffer.End);
                throw new JsonTooLargeException(maxBytes);
            }

            if (result.IsCompleted)
            {
                try
                {
                    // WAITS FOR THE WHOLE DOCUMENT. JSON cannot be deserialised
                    // incrementally into an object graph — a closing brace can change
                    // what an earlier field meant — so the alternative to buffering is
                    // a streaming reader, which is a different API for a different
                    // job. The bound above is what makes buffering safe.
                    return Deserialize<T>(buffer);
                }
                finally
                {
                    source.AdvanceTo(buffer.End);
                }
            }

            // Examined everything, consumed nothing: the next read waits for more.
            source.AdvanceTo(buffer.Start, buffer.End);
        }
    }

    /// <inheritdoc />
    public async ValueTask WriteAsync<T>(PipeWriter destination, T value, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);

        Serialize(destination, value);
        await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>A JSON document exceeded the caller's ceiling.</summary>
public sealed class JsonTooLargeException(long limit)
    : Exception($"The JSON document exceeded the {limit}-byte limit.")
{
    /// <summary>The limit that was exceeded.</summary>
    public long Limit { get; } = limit;
}
