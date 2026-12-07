using System;
using System.Buffers;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;

namespace Hkm.Plugin.Json.Api.Contracts;

/// <summary>
/// JSON to and from UTF-8 bytes.
/// </summary>
/// <remarks>
/// <para>
/// BYTES, NOT STRINGS, AND THAT IS THE WHOLE INTERFACE. JSON on the wire is UTF-8;
/// a C# string is UTF-16. Every <c>Deserialize(string)</c> on a request path
/// therefore pays a transcode of the whole payload into a string that exists only to
/// be thrown away — and for a 1 MB request body that is a megabyte of UTF-16 on the
/// large object heap, per request. Reading straight from the request's buffers skips
/// both.
/// </para>
/// <para>
/// THE PIPE OVERLOADS ARE THE ONES TO REACH FOR on a server. They read from the
/// request's own segments and write into the response's own segments, so a JSON
/// endpoint's steady-state allocation is the deserialised object and nothing else.
/// </para>
/// </remarks>
public interface IJsonCodec
{
    /// <summary>Deserialise from UTF-8 bytes.</summary>
    T? Deserialize<T>(ReadOnlySpan<byte> utf8);

    /// <summary>Deserialise from a possibly-segmented buffer, without flattening it.</summary>
    T? Deserialize<T>(in ReadOnlySequence<byte> utf8);

    /// <summary>Serialise into a buffer writer — a response body, typically.</summary>
    void Serialize<T>(IBufferWriter<byte> destination, T value);

    /// <summary>Serialise to UTF-8 bytes.</summary>
    byte[] SerializeToUtf8<T>(T value);

    // THE TYPE-BASED OVERLOADS exist for a caller that learns the type at runtime —
    // the HTTP action bridge reads a handler's payload type out of the kernel's
    // compiled manifest, so it has a Type and no generic parameter to put it in.
    // Reflecting over MakeGenericMethod at the call site would allocate and cache
    // per type to reach the same place the serialiser already gets to.

    /// <summary>Deserialise from UTF-8 bytes into a runtime-known type.</summary>
    object? Deserialize(ReadOnlySpan<byte> utf8, Type type);

    /// <summary>Deserialise from a segmented buffer into a runtime-known type.</summary>
    object? Deserialize(in ReadOnlySequence<byte> utf8, Type type);

    /// <summary>Read a whole document from a pipe into a runtime-known type.</summary>
    ValueTask<object?> ReadAsync(PipeReader source, Type type, long maxBytes, CancellationToken cancellationToken = default);

    /// <summary>
    /// Read a whole JSON document from a pipe and deserialise it.
    /// </summary>
    /// <param name="maxBytes">
    /// The ceiling. Required, not optional: a deserialiser reading until the pipe
    /// completes will buffer whatever the client sends, so the bound has to come from
    /// the caller that knows what this endpoint accepts.
    /// </param>
    ValueTask<T?> ReadAsync<T>(PipeReader source, long maxBytes, CancellationToken cancellationToken = default);

    /// <summary>Serialise straight into a pipe and flush.</summary>
    ValueTask WriteAsync<T>(PipeWriter destination, T value, CancellationToken cancellationToken = default);
}
