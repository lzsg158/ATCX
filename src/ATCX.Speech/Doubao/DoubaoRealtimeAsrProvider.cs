using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ATCX.Speech.Asr;

namespace ATCX.Speech.Doubao;

/// <summary>Configuration for the Volcengine Realtime ASR endpoint.</summary>
public sealed record DoubaoAsrOptions(
    string Delay = "high",
    int SilenceDurationMilliseconds = 800)
{
    public string ApiKey { get; init; } = string.Empty;
    public const string ApiKeyEnvironmentVariable = "ATCX_SPEECH_DOUBAO_ASR_API_KEY";
    public static readonly Uri Endpoint = new("wss://openspeech.bytedance.com/api/v3/speech-to-text/realtime");

    public void Validate()
    {
        if (Delay is not ("low" or "medium" or "high"))
            throw new ArgumentOutOfRangeException(nameof(Delay), "Delay must be low, medium or high.");
        if (SilenceDurationMilliseconds is < 100 or > 5000)
            throw new ArgumentOutOfRangeException(nameof(SilenceDurationMilliseconds));
    }
}

/// <summary>
/// Real Volcengine Realtime ASR adapter. Sends PCM audio frames and yields only transcripts
/// actually returned by the service. No local/mock transcript generation is performed.
/// </summary>
public sealed class DoubaoRealtimeAsrProvider : IAsrProvider
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly DoubaoAsrOptions _options;

    public string Name => "Doubao Realtime ASR 2.0";

    public DoubaoRealtimeAsrProvider(DoubaoAsrOptions? options = null)
    {
        _options = options ?? new DoubaoAsrOptions();
        _options.Validate();
    }

    public async IAsyncEnumerable<AsrProviderUpdate> RecognizeAsync(
        IAsyncEnumerable<AudioChunk> audio,
        AsrRequestOptions options,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(audio);
        ArgumentNullException.ThrowIfNull(options);
        var apiKey = string.IsNullOrWhiteSpace(_options.ApiKey)
            ? Environment.GetEnvironmentVariable(DoubaoAsrOptions.ApiKeyEnvironmentVariable)
            : _options.ApiKey;
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException(
                $"Missing Doubao ASR API key. Set {DoubaoAsrOptions.ApiKeyEnvironmentVariable}.");

        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("X-Api-Key", apiKey);
        await socket.ConnectAsync(DoubaoAsrOptions.Endpoint, cancellationToken).ConfigureAwait(false);

        await SendJsonAsync(socket, new
        {
            type = "session.create",
            event_id = NewEventId(),
            session = new
            {
                type = "transcription",
                audio = new
                {
                    input = new
                    {
                        format = new { type = "pcm", rate = 16000 },
                        transcription = new
                        {
                            model = "seed-asr-realtime-2.0",
                            delay = _options.Delay,
                            keywords = BuildKeywords(options)
                        },
                        turn_detection = new
                        {
                            type = "server_vad",
                            silence_duration_ms = _options.SilenceDurationMilliseconds
                        }
                    }
                }
            }
        }, cancellationToken).ConfigureAwait(false);

        // The protocol requires session.created before the first audio append.
        while (true)
        {
            var message = await ReceiveJsonAsync(socket, cancellationToken).ConfigureAwait(false);
            if (message is null) throw new WebSocketException("ASR socket closed before session.created.");
            using var document = JsonDocument.Parse(message);
            var root = document.RootElement;
            var type = GetString(root, "type");
            if (type == "session.created") break;
            if (type == "error" || type == "session.failed")
                throw CreateServiceException(root);
        }

        using var sessionCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task<string?>? receiveTask = null;
        var sendTask = SendAudioAndCloseAsync(socket, audio, sessionCancellation.Token);

        try
        {
            while (true)
            {
                receiveTask = ReceiveJsonAsync(socket, sessionCancellation.Token);
                await Task.WhenAny(receiveTask, sendTask).ConfigureAwait(false);
                if (sendTask.IsFaulted || sendTask.IsCanceled)
                    await sendTask.ConfigureAwait(false);

                var message = await receiveTask.ConfigureAwait(false);
                receiveTask = null;
                if (message is null)
                    throw new WebSocketException("ASR socket closed before session.closed.");
                using var document = JsonDocument.Parse(message);
                var root = document.RootElement;
                var type = GetString(root, "type");

                if (type == "error" || type == "session.failed")
                    throw CreateServiceException(root);

                if (type == "conversation.item.input_audio_transcription.partial")
                {
                    var transcript = GetString(root, "partial_transcript");
                    if (!string.IsNullOrWhiteSpace(transcript))
                        yield return new AsrProviderUpdate(transcript, null, null, false);
                }
                else if (type == "conversation.item.input_audio_transcription.completed")
                {
                    var transcript = GetString(root, "transcript");
                    if (!string.IsNullOrWhiteSpace(transcript))
                        yield return new AsrProviderUpdate(transcript, null, null, true);
                }
                else if (type == "session.closed")
                {
                    await sendTask.ConfigureAwait(false);
                    break;
                }
            }
        }
        finally
        {
            await sessionCancellation.CancelAsync().ConfigureAwait(false);
            if (receiveTask is not null)
            {
                try { await receiveTask.ConfigureAwait(false); }
                catch (OperationCanceledException) { }
                catch (WebSocketException) { }
            }
            try { await sendTask.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (WebSocketException) { }
            if (socket.State == WebSocketState.Open)
            {
                try
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure,
                        "client finished", CancellationToken.None).ConfigureAwait(false);
                }
                catch (WebSocketException) { }
            }
        }
    }

    private static async Task SendAudioAndCloseAsync(
        ClientWebSocket socket,
        IAsyncEnumerable<AudioChunk> audio,
        CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var chunk in audio.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                chunk.Validate();
            if (!string.Equals(chunk.ContentType, "audio/pcm", StringComparison.OrdinalIgnoreCase) ||
                chunk.SampleRate != 16000 || chunk.Channels != 1)
                throw new InvalidDataException("Doubao Realtime ASR requires mono 16 kHz PCM audio.");
            if (chunk.Data.Length % 2 != 0)
                throw new InvalidDataException("16-bit PCM audio must contain an even number of bytes.");

            await SendJsonAsync(socket, new
            {
                type = "input_audio_buffer.append",
                event_id = NewEventId(),
                audio = Convert.ToBase64String(chunk.Data.Span)
                }, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // StopAsync ended the microphone stream. Close input normally so the service can
            // finalize the last utterance; only operation cancellation aborts the connection.
        }

        await SendJsonAsync(socket, new
        {
            type = "session.close",
            event_id = NewEventId()
        }, cancellationToken).ConfigureAwait(false);
    }

    private static async Task SendJsonAsync(ClientWebSocket socket, object payload, CancellationToken cancellationToken)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
        await socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true,
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<string?> ReceiveJsonAsync(ClientWebSocket socket, CancellationToken cancellationToken)
    {
        using var message = new MemoryStream();
        var buffer = new byte[16 * 1024];
        while (true)
        {
            var result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken)
                .ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close) return null;
            if (result.MessageType != WebSocketMessageType.Text)
                throw new InvalidDataException("Doubao Realtime ASR returned a non-text WebSocket frame.");
            message.Write(buffer, 0, result.Count);
            if (message.Length > 1024 * 1024)
                throw new InvalidDataException("Doubao Realtime ASR event exceeded the 1 MiB safety limit.");
            if (result.EndOfMessage) break;
        }
        return Encoding.UTF8.GetString(message.ToArray());
    }

    private static Exception CreateServiceException(JsonElement root)
    {
        var error = root.TryGetProperty("error", out var value) ? value : default;
        var code = GetString(error, "code");
        var message = GetString(error, "message");
        return new InvalidOperationException(
            $"Doubao Realtime ASR failed{(string.IsNullOrWhiteSpace(code) ? string.Empty : $" ({code})")}: " +
            (string.IsNullOrWhiteSpace(message) ? "No error detail was supplied." : message));
    }

    private static string? GetString(JsonElement element, string propertyName) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(propertyName, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string[]? BuildKeywords(AsrRequestOptions options)
    {
        var terms = new List<string>();
        if (!string.IsNullOrWhiteSpace(options.CallsignHint))
            terms.Add(options.CallsignHint.Trim());
        if (options.Keywords is not null)
            terms.AddRange(options.Keywords.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()));

        var unique = terms.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (unique.Length > 100)
            throw new ArgumentOutOfRangeException(nameof(options), "Realtime ASR accepts at most 100 unique keyword hints.");
        return unique.Length == 0 ? null : unique;
    }

    private static string NewEventId() => Guid.NewGuid().ToString("N");
}
