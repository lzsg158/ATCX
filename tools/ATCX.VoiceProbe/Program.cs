using ATCX.Audio.Windows;
using ATCX.Speech;
using ATCX.Speech.Doubao;
using ATCX.Speech.VoicePro;
using NAudio.Wave;

if (!OperatingSystem.IsWindows())
{
    Console.Error.WriteLine("Windows audio devices required; no live test executed.");
    return 2;
}
if (args is not (["--preflight"] or ["--live", "zh" or "en"]))
{
    Console.Error.WriteLine("Usage: --preflight | --live zh | --live en");
    return 2;
}

try
{
    var microphones = WindowsMicrophoneCapture.GetDevices().Count;
    var speakers = WaveOut.DeviceCount;
    var asr = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(DoubaoAsrOptions.ApiKeyEnvironmentVariable));
    var tts = DoubaoTtsOptions.FromEnvironment();
    var hasTts = !string.IsNullOrWhiteSpace(tts.ApiKey);
    var voice = Environment.GetEnvironmentVariable("ATCX_PROBE_VOICE_ID");
    var hasVoice = !string.IsNullOrWhiteSpace(voice);
    Console.WriteLine($"inputs={microphones} outputs={speakers} ASR-config={asr} TTS-config={hasTts} voice-config={hasVoice}");
    if (!asr || !hasTts || !hasVoice || microphones == 0 || speakers == 0) return 2;
    if (args[0] == "--preflight") return 0;

    Console.WriteLine("Sends microphone audio and a fixed test prompt to Doubao; charges may apply.");
    Console.WriteLine("Use a headset. Type LIVE and press Enter, then say the test call sign and pause.");
    if (Console.IsInputRedirected || Console.ReadLine() != "LIVE") return 2;
    var language = args[1] == "zh" ? SpeechLanguage.ChineseMandarin : SpeechLanguage.InternationalEnglish;
    var snapshot = await VoiceDeviceProbe.RunAsync(new WindowsMicrophoneCapture(), new DoubaoRealtimeAsrProvider(),
        new DoubaoTtsProvider(tts), new WindowsAudioOutput(), language, voice!, TimeSpan.FromSeconds(30));
    foreach (var e in snapshot.Events)
        Console.WriteLine($"{e.Sequence} {e.Stage} {e.Elapsed.TotalMilliseconds:F1}ms {e.Fault}");
    Console.WriteLine($"Device path: {snapshot.Health}; check audibility manually. No accuracy verdict.");
    return snapshot.Health == VoiceHealth.Healthy && snapshot.Events.Last().Fault == VoiceFault.None ? 0 : 1;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Preflight or device failure: {VoiceDiagnostics.Classify(ex)}");
    return 1;
}
