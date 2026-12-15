using System.IO;
using System.Windows;
using ATCX.Core.Acc;
using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Speech.VoicePro;

namespace ATCX.Desktop;

public partial class FlightWindow
{
    private SimulatedCityBoundaryIndex? cityBoundaries;
    private SimulatedCityAnnouncer? cityTrack;
    private CancellationTokenSource? citySound;
    private long cityAudioUntil;
    private int cityRequest;
    private long citySeat;
    private DateTimeOffset cityAt;

    private async void LoadCityBoundaries(object sender, RoutedEventArgs e)
    {
        if (session is not null) { Feedback.Text = "请在开始航班前导入训练市界。"; return; }
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "ATCX SIM GeoJSON|*.geojson;*.json" };
        if (dialog.ShowDialog(this) != true) return;
        var file = dialog.FileName;
        var request = ++cityRequest;
        cityBoundaries = null;
        CityImport.IsEnabled = false;
        CityStatus.Text = "SIM · 正在检查训练市界";
        try
        {
            var index = await Task.Run(() =>
            {
                using var input = File.OpenRead(file);
                return SimulatedCityBoundaryIndex.Load(input);
            });
            if (request != cityRequest || !IsLoaded) return;
            var now = DateTimeOffset.UtcNow;
            if (session is not null || now < index.EffectiveUtc || now >= index.ExpiresUtc)
            {
                CityStatus.Text = "SIM · 航班已开始或市界不在有效期内，未启用";
                return;
            }
            RegisterSimulatedCityBoundaries(index);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            if (request == cityRequest) CityStatus.Text = "SIM · 市界无效或不可读，未启用";
        }
        finally { if (request == cityRequest) CityImport.IsEnabled = true; }
    }

    public void RegisterSimulatedCityBoundaries(SimulatedCityBoundaryIndex index)
    {
        ArgumentNullException.ThrowIfNull(index);
        if (session != null) throw new InvalidOperationException("Load city boundaries before the flight.");
        cityRequest++;
        CityImport.IsEnabled = true;
        cityBoundaries = index;
        ResetCityTrack();
    }

    private void ClearCityBoundaries(object sender, RoutedEventArgs e)
    {
        cityRequest++;
        CityImport.IsEnabled = true;
        cityBoundaries = null;
        ResetCityTrack();
    }

    private void ResetCityTrack()
    {
        SuspendCityTrack();
        cityTrack = null;
        CityStatus.Text = cityBoundaries is { } index
            ? $"SIM · 普通话区调 · 市界 {index.CityCount} 城，缺 {index.MissingCityIds.Count} 城 · 不调谐 COM"
            : "逐城区调未启用 · 仅供模拟，不调谐 COM";
    }

    private void StopCitySound()
    {
        Volatile.Write(ref cityAudioUntil, 0);
        if (citySound is { } playing) _ = playing.CancelAsync();
        citySound = null;
    }

    // Only fresh confirmations in the same city renew queued or in-progress sound.
    // The timer also runs when the dispatcher is blocked; the player reads no WPF state.
    private void RenewCitySound()
    {
        if (citySound is not { } playing || cityBoundaries is null) return;
        var until = cityAt.AddSeconds(3);
        if (cityBoundaries.ExpiresUtc < until) until = cityBoundaries.ExpiresUtc;
        Volatile.Write(ref cityAudioUntil, until.UtcTicks);
        var delay = until - DateTimeOffset.UtcNow;
        if (delay <= TimeSpan.Zero) StopCitySound();
        else playing.CancelAfter(delay);
    }

    internal void SuspendCityTrack()
    {
        StopCitySound();
        cityTrack?.Suspend();
        if (cityBoundaries != null) CityStatus.Text = "SIM · 等待区调席和有效位置";
    }

    private bool CityEligible => session is { Phase: FlightPhase.Climb or FlightPhase.Cruise or FlightPhase.Descent,
        IsHolding: false, Unable: false, InGoAround: false } && driver?.Automation is
        { Handoffs.Owner: ControllerPosition.Center, Handoffs.IsPending: false, Clearances.Connected: true,
            AirspaceStatus: null or SectorStatus.Owned };

    private bool CityAudioAllowed => pendingDistress == 0 && ptt is null && Speak.IsChecked == true &&
        driver?.Automation.Clearances.Current?.Status != ClearanceStatus.AwaitingReadback;

    // Also run when no more telemetry arrives. Never retain queued audio through loss or expiry.
    private void CheckCityTrack(DateTimeOffset now)
    {
        if (cityTrack is null || cityBoundaries is null) return;
        if (!CityEligible || citySeat != driver!.Automation.Handoffs.Id ||
            (now - cityAt).TotalSeconds is < 0 or > 3 || now >= cityBoundaries.ExpiresUtc ||
            session!.Inputs.Observe(now).Mode != TrackingMode.Simulator)
            SuspendCityTrack();
        else if (!CityAudioAllowed) StopCitySound();
    }

    // Called only for the same primary frame already offered to FlightInputs. Never use GPS NEXT.
    public void PublishPositionedSample(FlightSample sample, double latitude, double longitude,
        SimulatorNavigation? gps = null, bool phaseHint = false) =>
        PublishPositionedSample(sample, latitude, longitude, gps, phaseHint, null);

    // One SimConnect frame, one inputs publication. Neither city nor route observations
    // may republish the sample and displace its correlated indicated airspeed.
    internal void PublishPositionedSample(FlightSample sample, double latitude, double longitude,
        SimulatorNavigation? gps, bool phaseHint, double? indicatedSpeedKnots)
    {
        Publish(sample, gps, phaseHint, indicatedSpeedKnots, new GeoPoint(latitude, longitude));
        if (cityBoundaries is null || session is null || driver is null) return;
        var now = DateTimeOffset.UtcNow;
        var live = driver.Automation;
        var observation = session.Inputs.Observe(now);
        cityTrack ??= new(cityBoundaries, session.Flight.Callsign);
        var entry = cityTrack.Observe(observation, sample, latitude, longitude, session.Phase,
            live.Handoffs.Owner, live.Handoffs.Id, !CityEligible, now);
        // Departed cities are ordered history, never late contact commands or TTS.
        foreach (var transit in cityTrack.Transits)
            Write("SIM · 估算途经", $"{transit.Name}区调（{transit.Channel}），仅作航迹记录。");
        var segmentInfo = cityTrack.SegmentUnverified ? " · 两点间航迹未核实" : "";
        cityAt = sample.At;
        citySeat = live.Handoffs.Id;
        if (cityTrack.Current is not { } current)
        {
            StopCitySound();
            CityStatus.Text = now >= cityBoundaries.ExpiresUtc ? "SIM · 市界已过期，停止播报" :
                CityEligible ? "SIM · 市界未确认或资料缺失，不推测城市" + segmentInfo : "SIM · 等待区调席和有效位置";
            return;
        }
        CityStatus.Text = $"SIM · {current.Name}区调 {current.Channel} · 仅模拟，不调谐 COM{segmentInfo}";
        if (entry is null)
        {
            if (CityAudioAllowed) RenewCitySound();
            else StopCitySound();
            return;
        }
        StopCitySound();
        Write("SIM · 区调", entry.Text);
        if (!CityAudioAllowed || radio is null || transport?.VoiceEnabled != true) return;
        SpeakCity(entry, session, transport, radio);
    }

    private async void SpeakCity(SimulatedCityCall entry, FlightContinuityEngine flight,
        VoiceTransport channel, VoiceRadio scheduler)
    {
        var generation = channel.Generation;
        var call = new FlightContact(flight.Phase, ControllerPosition.Center, ATCX.Core.Domain.Language.ChineseMandarin,
            TrackingMode.Simulator, flight.Navigation.Compare(flight.Flight), entry.Spoken);
        using var limit = new CancellationTokenSource();
        citySound = limit;
        RenewCitySound();
        try
        {
            var id = checked(++nextMessage);
            var status = await scheduler.EnqueueAsync(generation, $"city-{id}", call,
                (c, voices, token) => voice.SpeakAsync(c, voices, token, diagnostics: channel.Diagnostics,
                    generation: generation), token: limit.Token,
                stillValid: () => DateTimeOffset.UtcNow.UtcTicks < Volatile.Read(ref cityAudioUntil));
            if (!ReferenceEquals(citySound, limit) || !channel.IsCurrent(generation)) return;
            if (status != RadioStatus.Played) AudioInfo.Text = "区调播报未完成，已显示文字";
            if (status == RadioStatus.Unavailable)
            {
                channel.Fallback(generation, VoiceStage.Playback, VoiceFault.Service);
                scheduler.Suspend();
            }
        }
        finally { if (ReferenceEquals(citySound, limit)) citySound = null; }
    }
}
