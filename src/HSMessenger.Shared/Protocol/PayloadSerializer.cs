using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace HSMessenger.Shared.Protocol;

/// <summary>
/// Serializes and deserializes message payloads.
/// </summary>
public static class PayloadSerializer
{
    private static readonly JsonSerializerOptions _options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters =
        {
            new JsonStringEnumConverter(JsonNamingPolicy.CamelCase),
            new ByteArrayConverter()
        },
        TypeInfoResolver = new PayloadTypeResolver()
    };

    /// <summary>
    /// Serializes a payload to JSON bytes.
    /// </summary>
    public static byte[] Serialize(MessagePayload payload)
    {
        var json = JsonSerializer.Serialize(payload, payload.GetType(), _options);
        return System.Text.Encoding.UTF8.GetBytes(json);
    }

    /// <summary>
    /// Deserializes JSON bytes to a payload.
    /// </summary>
    public static MessagePayload? Deserialize(byte[] data, MessageType messageType)
    {
        if (data.Length == 0)
            return null;

        var json = System.Text.Encoding.UTF8.GetString(data);
        var payloadType = GetPayloadType(messageType);

        if (payloadType == null)
            return null;

        return JsonSerializer.Deserialize(json, payloadType, _options) as MessagePayload;
    }

    /// <summary>
    /// Gets the payload type for a message type.
    /// </summary>
    private static Type? GetPayloadType(MessageType messageType)
    {
        return messageType switch
        {
            MessageType.Hello => typeof(HelloPayload),
            MessageType.HelloAck => typeof(HelloAckPayload),
            MessageType.KeyExchange => typeof(KeyExchangePayload),
            MessageType.KeyExchangeAck => typeof(KeyExchangeAckPayload),
            MessageType.SessionEstablished => typeof(SessionEstablishedPayload),
            MessageType.TrustRequest => typeof(TrustRequestPayload),
            MessageType.TrustResponse => typeof(TrustResponsePayload),
            MessageType.IdentityAnnounce => typeof(IdentityAnnouncePayload),
            MessageType.TextMessage => typeof(TextMessagePayload),
            MessageType.TextMessageAck => typeof(MessageAckPayload),
            MessageType.MessageDelivered => typeof(MessageAckPayload),
            MessageType.MessageRead => typeof(MessageAckPayload),
            MessageType.FileOffer => typeof(FileOfferPayload),
            MessageType.FileOfferAck => typeof(FileOfferAckPayload),
            MessageType.FileChunk => typeof(FileChunkPayload),
            MessageType.FileChunkAck => typeof(FileChunkAckPayload),
            MessageType.FileComplete => typeof(FileCompletePayload),
            MessageType.VoiceOffer => typeof(VoiceOfferPayload),
            MessageType.VoiceOfferAck => typeof(VoiceOfferAckPayload),
            MessageType.VoiceChunk => typeof(VoiceChunkPayload),
            MessageType.VoiceChunkAck => typeof(VoiceChunkAckPayload),
            MessageType.VoiceComplete => typeof(VoiceCompletePayload),
            MessageType.DiscoveryAnnounce => typeof(DiscoveryAnnouncePayload),
            MessageType.DiscoveryRequest => typeof(DiscoveryRequestPayload),
            MessageType.DiscoveryResponse => typeof(DiscoveryResponsePayload),
            MessageType.NetworkStatus => typeof(NetworkStatusPayload),
            MessageType.SwitchTransport => typeof(SwitchTransportPayload),
            MessageType.SwitchTransportAck => typeof(SwitchTransportAckPayload),
            MessageType.Ping => typeof(PingPayload),
            MessageType.Pong => typeof(PongPayload),
            MessageType.Error => typeof(ErrorPayload),
            MessageType.Disconnect => typeof(DisconnectPayload),
            _ => null
        };
    }
}

/// <summary>
/// JSON converter for byte arrays (base64 encoding).
/// </summary>
internal sealed class ByteArrayConverter : JsonConverter<byte[]>
{
    public override byte[] Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
            return Array.Empty<byte>();

        var base64 = reader.GetString();
        return string.IsNullOrEmpty(base64) ? Array.Empty<byte>() : Convert.FromBase64String(base64);
    }

    public override void Write(Utf8JsonWriter writer, byte[] value, JsonSerializerOptions options)
    {
        if (value == null || value.Length == 0)
        {
            writer.WriteNullValue();
            return;
        }
        writer.WriteStringValue(Convert.ToBase64String(value));
    }
}

/// <summary>
/// Type resolver for polymorphic payload deserialization.
/// </summary>
internal sealed class PayloadTypeResolver : DefaultJsonTypeInfoResolver
{
    public override JsonTypeInfo GetTypeInfo(Type type, JsonSerializerOptions options)
    {
        var typeInfo = base.GetTypeInfo(type, options);

        if (type == typeof(MessagePayload))
        {
            typeInfo.PolymorphismOptions = new JsonPolymorphismOptions
            {
                TypeDiscriminatorPropertyName = "$type",
                IgnoreUnrecognizedTypeDiscriminators = true,
                DerivedTypes =
                {
                    new JsonDerivedType(typeof(HelloPayload), "hello"),
                    new JsonDerivedType(typeof(HelloAckPayload), "helloAck"),
                    new JsonDerivedType(typeof(KeyExchangePayload), "keyExchange"),
                    new JsonDerivedType(typeof(KeyExchangeAckPayload), "keyExchangeAck"),
                    new JsonDerivedType(typeof(SessionEstablishedPayload), "sessionEstablished"),
                    new JsonDerivedType(typeof(TrustRequestPayload), "trustRequest"),
                    new JsonDerivedType(typeof(TrustResponsePayload), "trustResponse"),
                    new JsonDerivedType(typeof(IdentityAnnouncePayload), "identityAnnounce"),
                    new JsonDerivedType(typeof(TextMessagePayload), "textMessage"),
                    new JsonDerivedType(typeof(MessageAckPayload), "messageAck"),
                    new JsonDerivedType(typeof(FileOfferPayload), "fileOffer"),
                    new JsonDerivedType(typeof(FileOfferAckPayload), "fileOfferAck"),
                    new JsonDerivedType(typeof(FileChunkPayload), "fileChunk"),
                    new JsonDerivedType(typeof(FileChunkAckPayload), "fileChunkAck"),
                    new JsonDerivedType(typeof(FileCompletePayload), "fileComplete"),
                    new JsonDerivedType(typeof(VoiceOfferPayload), "voiceOffer"),
                    new JsonDerivedType(typeof(VoiceOfferAckPayload), "voiceOfferAck"),
                    new JsonDerivedType(typeof(VoiceChunkPayload), "voiceChunk"),
                    new JsonDerivedType(typeof(VoiceChunkAckPayload), "voiceChunkAck"),
                    new JsonDerivedType(typeof(VoiceCompletePayload), "voiceComplete"),
                    new JsonDerivedType(typeof(DiscoveryAnnouncePayload), "discoveryAnnounce"),
                    new JsonDerivedType(typeof(DiscoveryRequestPayload), "discoveryRequest"),
                    new JsonDerivedType(typeof(DiscoveryResponsePayload), "discoveryResponse"),
                    new JsonDerivedType(typeof(NetworkStatusPayload), "networkStatus"),
                    new JsonDerivedType(typeof(SwitchTransportPayload), "switchTransport"),
                    new JsonDerivedType(typeof(SwitchTransportAckPayload), "switchTransportAck"),
                    new JsonDerivedType(typeof(PingPayload), "ping"),
                    new JsonDerivedType(typeof(PongPayload), "pong"),
                    new JsonDerivedType(typeof(ErrorPayload), "error"),
                    new JsonDerivedType(typeof(DisconnectPayload), "disconnect")
                }
            };
        }

        return typeInfo;
    }
}