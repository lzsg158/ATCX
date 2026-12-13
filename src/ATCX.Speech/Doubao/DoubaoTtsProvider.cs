using System.Buffers.Binary;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace ATCX.Speech.Doubao;

/// <summary>
/// Doubao TTS 2.0 V3 unidirectional WebSocket adapter.
/// API key is read from ATCX_SPEECH_DOUBAO_API_KEY unless explicitly supplied.
/// Audio chunks are concatenated into the returned stream; caller owns/disposes it.
/// </summary>
public sealed class DoubaoTtsProvider : ITtsProvider
{
    private static readonly Uri Endpoint = new("wss://openspeech.bytedance.com/api/v3/tts/unidirectional/stream");
    private const int EventTtsResponse = 352;
    private const int EventSessionFinished = 152;
    private const int EventSessionFailed = 153;

    private readonly DoubaoTtsOptions _options;

    public string Name => "Doubao TTS 2.0";

    public DoubaoTtsProvider(DoubaoTtsOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    public async Task<SpeechAudio> SynthesizeAsync(
        SpeechRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Text))
            throw new ArgumentException("TTS text cannot be empty.", nameof(request));

        var apiKey = Environment.GetEnvironmentVariable(DoubaoTtsOptions.ApiKeyEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(apiKey)) apiKey = _options.ApiKey;
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException($"Missing Doubao API key. Set {DoubaoTtsOptions.ApiKeyEnvironmentVariable}.");
        if (request.Speed < 0.5 || request.Speed > 2.0)
            throw new ArgumentOutOfRangeException(nameof(request), "Doubao speech speed must be between 0.5x and 2.0x.");

        var voiceId = !string.IsNullOrWhiteSpace(request.VoiceId)
            ? request.VoiceId
            : request.Language == SpeechLanguage.ChineseMandarin
                ? _options.MandarinVoiceId
                : _options.EnglishVoiceId;
        if (string.IsNullOrWhiteSpace(voiceId))
            throw new InvalidOperationException("Missing Doubao voice ID for the selected language.");

        var resourceId = Environment.GetEnvironmentVariable(DoubaoTtsOptions.ResourceIdEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(resourceId)) resourceId = _options.ResourceId;
        if (string.IsNullOrWhiteSpace(resourceId)) resourceId = "seed-tts-2.0";

        var requestId = Guid.NewGuid().ToString();
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("X-Api-Key", apiKey);
        socket.Options.SetRequestHeader("X-Api-Resource-Id", resourceId);
        socket.Options.SetRequestHeader("X-Api-Request-Id", requestId);
        await socket.ConnectAsync(Endpoint, cancellationToken);

        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            user = new { uid = "atcx-client" },
            req_params = new
            {
                text = request.Text,
                speaker = voiceId,
                audio_params = new
                {
                    format = _options.OutputFormat,
                    sample_rate = _options.SampleRate,
                    speech_rate = (int)Math.Round((request.Speed - 1.0) * 100)
                }
            }
        });

        // V3 unidirectional SendText frame: 4-byte header + uint32 big-endian JSON length + JSON.
        var packet = new byte[8 + payload.Length];
        packet[0] = 0x11;
        packet[1] = 0x10;
        packet[2] = 0x10;
        packet[3] = 0x00;
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(4, 4), (uint)payload.Length);
        payload.CopyTo(packet.AsSpan(8));
        await socket.SendAsync(packet, WebSocketMessageType.Binary, true, cancellationToken);

        using var audio = new MemoryStream();
        var receiveBuffer = new byte[64 * 1024];
        var finished = false;

        while (!finished)
        {
            using var message = new MemoryStream();
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(new ArraySegment<byte>(receiveBuffer), cancellationToken);
                if (result.MessageType == WebSocketMessageType.Close)
                    throw new WebSocketException("Doubao closed the connection before TTS completed.");
                if (result.MessageType != WebSocketMessageType.Binary)
                    throw new InvalidDataException("Unexpected non-binary frame from Doubao TTS.");
                message.Write(receiveBuffer, 0, result.Count);
            } while (!result.EndOfMessage);

            var frame = message.ToArray();
            if (frame.Length < 4) throw new InvalidDataException("Invalid Doubao TTS frame header.");

            var messageType = frame[1] >> 4;
            if (messageType == 0x0F)
                throw new InvalidOperationException("Doubao TTS returned an error frame: " +
                    Convert.ToHexString(frame.AsSpan(4)));

            var flags = frame[1] & 0x0F;
            var offset = 4;
            int eventId = -1;
            if ((flags & 0x04) != 0)
            {
                if (frame.Length < offset + 4) throw new InvalidDataException("Truncated event header.");
                eventId = BinaryPrimitives.ReadInt32BigEndian(frame.AsSpan(offset, 4));
                offset += 4;
            }

            // Server response frames include session id and payload length.
            if (frame.Length < offset + 4) continue;
            var sessionLength = checked((int)BinaryPrimitives.ReadUInt32BigEndian(frame.AsSpan(offset, 4)));
            offset += 4;
            if (sessionLength < 0 || frame.Length < offset + sessionLength + 4)
                throw new InvalidDataException("Invalid Doubao TTS session field.");
            offset += sessionLength;

            var payloadLength = checked((int)BinaryPrimitives.ReadUInt32BigEndian(frame.AsSpan(offset, 4)));
            offset += 4;
            if (payloadLength < 0 || frame.Length < offset + payloadLength)
                throw new InvalidDataException("Invalid Doubao TTS payload length.");

            if (eventId == EventTtsResponse || messageType == 0x0B)
                audio.Write(frame, offset, payloadLength);
            else if (eventId == EventSessionFailed)
            {
                var errorText = Encoding.UTF8.GetString(frame, offset, payloadLength);
                throw new InvalidOperationException("Doubao TTS session failed: " + errorText);
            }
            else if (eventId == EventSessionFinished)
                finished = true;
        }

        if (audio.Length == 0)
            throw new InvalidDataException("Doubao TTS completed without returning audio.");

        audio.Position = 0;
        return new SpeechAudio(audio, "audio/mpeg", Name,
            requestId);
    }
}
