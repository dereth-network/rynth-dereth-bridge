using System;
using System.Buffers;
using System.Collections.Generic;
using System.Text.Json;

namespace RemotePlugin.Sdk;

/// <summary>
/// JSON to <see cref="PluginValue"/> and back, with <c>{"$blob": n}</c> naming the frame's attachments.
/// Written over <see cref="Utf8JsonReader"/> and <see cref="Utf8JsonWriter"/> alone: no reflection, so
/// it trims and compiles ahead of time.
/// </summary>
public static class JsonCodec
{
    /// <summary>The marker key: an object whose only key it is names an attachment.</summary>
    public const string BlobKey = "$blob";

    /// <summary>Reads one frame's JSON, which must be an object, resolving its blob markers against <paramref name="attachments"/>.</summary>
    public static PluginValue Decode(ReadOnlySpan<byte> json, IReadOnlyList<ReadOnlyMemory<byte>> attachments)
    {
        var reader = new Utf8JsonReader(json, new JsonReaderOptions
        {
            MaxDepth = FrameLimits.MaxDepth,
            CommentHandling = JsonCommentHandling.Disallow,
            AllowTrailingCommas = false,
        });
        int values = 0;
        try
        {
            if (!reader.Read())
            {
                throw new ProtocolException("The frame's JSON is empty.");
            }
            if (reader.TokenType != JsonTokenType.StartObject)
            {
                throw new ProtocolException("A frame's JSON is one object.");
            }
            var root = ReadValue(ref reader, attachments, ref values);
            if (root.Kind != ValueKind.Map)
            {
                throw new ProtocolException("A frame's JSON is one object, not a $blob marker.");
            }
            if (reader.Read())
            {
                throw new ProtocolException("The frame's JSON has more after its object.");
            }
            return root;
        }
        catch (JsonException e)
        {
            throw new ProtocolException("The frame's JSON is malformed: " + e.Message, e);
        }
        catch (InvalidOperationException e)
        {
            throw new ProtocolException("The frame's JSON is malformed: " + e.Message, e);
        }
    }

    private static PluginValue ReadValue(ref Utf8JsonReader reader, IReadOnlyList<ReadOnlyMemory<byte>> attachments, ref int values)
    {
        if (++values > FrameLimits.MaxJsonValues)
        {
            throw new FrameLimitException($"The frame's JSON holds more than {FrameLimits.MaxJsonValues} values.");
        }
        switch (reader.TokenType)
        {
            case JsonTokenType.Null:
                return PluginValue.Null;
            case JsonTokenType.True:
                return PluginValue.True;
            case JsonTokenType.False:
                return PluginValue.False;
            case JsonTokenType.String:
                return PluginValue.From(reader.GetString()!);
            case JsonTokenType.Number:
                if (reader.TryGetInt64(out long integer))
                {
                    return PluginValue.From(integer);
                }
                if (reader.TryGetDouble(out double number) && double.IsFinite(number))
                {
                    return PluginValue.From(number);
                }
                throw new ProtocolException("A JSON number is out of range.");
            case JsonTokenType.StartArray:
            {
                var items = new List<PluginValue>();
                while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                {
                    items.Add(ReadValue(ref reader, attachments, ref values));
                }
                return PluginValue.List(items);
            }
            case JsonTokenType.StartObject:
            {
                var entries = new List<KeyValuePair<string, PluginValue>>();
                while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
                {
                    string key = reader.GetString()!;
                    reader.Read();
                    entries.Add(new KeyValuePair<string, PluginValue>(key, ReadValue(ref reader, attachments, ref values)));
                }
                if (entries.Count == 1 && entries[0].Key == BlobKey)
                {
                    return ResolveBlob(entries[0].Value, attachments);
                }
                return PluginValue.Map(entries);
            }
            default:
                throw new ProtocolException($"Unexpected JSON token {reader.TokenType}.");
        }
    }

    private static PluginValue ResolveBlob(PluginValue index, IReadOnlyList<ReadOnlyMemory<byte>> attachments)
    {
        if (index.Kind != ValueKind.Integer)
        {
            throw new ProtocolException("A $blob marker's index is a whole number.");
        }
        long at = index.AsInt64();
        if (at < 0 || at >= attachments.Count)
        {
            throw new ProtocolException($"A $blob marker names attachment {at}, and the frame has {attachments.Count}.");
        }
        return PluginValue.FromBytes(attachments[(int)at]);
    }

    /// <summary>
    /// Writes <paramref name="value"/> as one frame's JSON. Each <see cref="ValueKind.Bytes"/> becomes the next
    /// attachment, in the order met. Throws <see cref="FrameLimitException"/> past a limit, before anything is sent.
    /// </summary>
    public static RawFrame Encode(PluginValue value)
    {
        if (value.Kind != ValueKind.Map)
        {
            throw new ArgumentException("A frame's JSON is one object.", nameof(value));
        }
        var buffer = new ArrayBufferWriter<byte>(256);
        var attachments = new List<ReadOnlyMemory<byte>>();
        int values = 0;
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { MaxDepth = FrameLimits.MaxDepth }))
        {
            WriteValue(writer, value, attachments, ref values);
        }
        var frame = new RawFrame(buffer.WrittenMemory, attachments);
        frame.CheckLimits();
        return frame;
    }

    private static void WriteValue(Utf8JsonWriter writer, PluginValue value, List<ReadOnlyMemory<byte>> attachments, ref int values)
    {
        if (++values > FrameLimits.MaxJsonValues)
        {
            throw new FrameLimitException($"The value holds more than {FrameLimits.MaxJsonValues} JSON values.");
        }
        switch (value.Kind)
        {
            case ValueKind.Null:
                writer.WriteNullValue();
                break;
            case ValueKind.Bool:
                writer.WriteBooleanValue(value.AsBool());
                break;
            case ValueKind.Integer:
                writer.WriteNumberValue(value.AsInt64());
                break;
            case ValueKind.Number:
                writer.WriteNumberValue(value.AsDouble());
                break;
            case ValueKind.String:
                writer.WriteStringValue(value.AsString());
                break;
            case ValueKind.Bytes:
                if (attachments.Count >= FrameLimits.MaxAttachments)
                {
                    throw new FrameLimitException($"The value holds more than {FrameLimits.MaxAttachments} byte attachments.");
                }
                ++values;
                writer.WriteStartObject();
                writer.WriteNumber(BlobKey, attachments.Count);
                writer.WriteEndObject();
                attachments.Add(value.AsBytes());
                break;
            case ValueKind.List:
                writer.WriteStartArray();
                foreach (var item in value.AsList())
                {
                    WriteValue(writer, item, attachments, ref values);
                }
                writer.WriteEndArray();
                break;
            case ValueKind.Map:
                var entries = value.AsMap();
                if (entries.Count == 1 && entries[0].Key == BlobKey)
                {
                    throw new ArgumentException("A map whose only key is $blob can't be sent: that object names an attachment.");
                }
                writer.WriteStartObject();
                foreach (var entry in entries)
                {
                    writer.WritePropertyName(entry.Key);
                    WriteValue(writer, entry.Value, attachments, ref values);
                }
                writer.WriteEndObject();
                break;
        }
    }

    internal static string Quote(string text) => "\"" + JsonEncodedText.Encode(text).ToString() + "\"";
}
