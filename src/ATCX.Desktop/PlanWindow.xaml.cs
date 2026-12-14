using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using ATCX.Core.Continuity;
using ATCX.Core.Plans;

namespace ATCX.Desktop;

public partial class PlanWindow : Window
{
    private readonly PlanHistory store = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ATCX", "plans"));
    private readonly CancellationTokenSource lifetime = new();
    private PlanDraft? draft;
    public PlanDraft? Selected { get; private set; }

    public PlanWindow(FlightIdentity identity, PlanDraft? active)
    {
        InitializeComponent();
        Origin.Text = identity.Origin;
        Destination.Text = identity.Destination;
        FlightCall.Text = identity.Callsign;
        Model.Text = identity.Aircraft;
        if (active is not null) ShowDraft(active);
        Loaded += async (_, _) => await RunAsync(RefreshAsync);
    }

    private void ShowDraft(PlanDraft loaded)
    {
        draft = loaded;
        Origin.Text = loaded.Plan.Navigation.Origin ?? "";
        Destination.Text = loaded.Plan.Navigation.Destination ?? "";
        FlightCall.Text = loaded.Plan.Callsign ?? FlightCall.Text;
        Model.Text = loaded.Plan.Aircraft ?? Model.Text;
        RouteBox.Text = loaded.Route;
        Detail.Text = loaded.IsManual ? "本机手动航路，未经导航验证。" :
            $"AIRAC {loaded.Plan.Navigation.PlanCycle ?? "未知"} · 航路点 {loaded.Plan.FixIdents.Count} 个。请核对航班信息，确认后再应用。";
    }

    private PlanDraft ReadDraft()
    {
        var identity = new FlightIdentity(Origin.Text.Trim().ToUpperInvariant(), Destination.Text.Trim().ToUpperInvariant(),
            FlightCall.Text.Trim().ToUpperInvariant(), Model.Text.Trim());
        if (!Regex.IsMatch(identity.Callsign, "^[A-Z0-9]{2,10}$") || identity.Aircraft.Length is 0 or > 24)
            throw new ArgumentException("请核对呼号与机型。");
        var edited = draft?.Edit(identity, RouteBox.Text) ?? PlanDraft.Manual(identity, RouteBox.Text);
        if (!edited.HasEndpoints) throw new ArgumentException("请核对两场四字码。");
        return edited with { Plan = edited.Plan with { Callsign = identity.Callsign, Aircraft = identity.Aircraft } };
    }

    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (!IsEnabled) return;
        IsEnabled = false;
        try { await action(lifetime.Token); }
        catch (OperationCanceledException) { Detail.Text = "已取消。"; }
        catch (Exception) { Detail.Text = "操作未完成，请核对账号、网络、计划和本机目录。当前航班保持原状。"; }
        finally { IsEnabled = true; }
    }

    private async Task RefreshAsync(CancellationToken token)
    {
        var keys = await Task.Run(store.Keys, token);
        History.ItemsSource = keys.Select(key => new
        {
            Key = key,
            Label = $"{key[..4]}-{key[4..6]}-{key[6..8]}  {key[8..10]}:{key[10..12]}:{key[12..14]}  {key[18..22]} → {key[23..27]}  ·  {key[28..34]}"
        }).ToArray();
        History.DisplayMemberPath = "Label";
        History.SelectedValuePath = "Key";
        History.SelectedIndex = keys.Count > 0 ? 0 : -1;
    }

    private async void Fetch(object sender, RoutedEventArgs e)
    {
        var kind = Kind.SelectedIndex == 0 ? AccountKind.PilotId : AccountKind.Username;
        var account = Account.Text;
        var id = StaticId.Text;
        Detail.Text = "正在读取 SimBrief…";
        await RunAsync(async token =>
        {
            var result = await new SimBriefReader().RefreshAsync(draft, kind, account, id, token);
            token.ThrowIfCancellationRequested();
            if (result.Failure == RefreshFailure.None) ShowDraft(result.Draft!);
            else Detail.Text = (result.Failure switch
            {
                RefreshFailure.Account => "账号、授权或历史编号不可用。",
                RefreshFailure.Network => "网络或服务异常。",
                RefreshFailure.Timeout => "读取超时。",
                _ => "返回计划不完整或损坏。"
            }) + "保留原内容，可重试、打开本机快照或手输航路。";
        });
    }

    private async void Restore(object sender, RoutedEventArgs e)
    {
        if (History.SelectedValue is not string key) { Detail.Text = "请先选择本机快照。"; return; }
        await RunAsync(async token =>
        {
            var loaded = await Task.Run(() => store.RestoreAsync(key, token), token);
            token.ThrowIfCancellationRequested();
            ShowDraft(loaded);
        });
    }

    private async void Save(object sender, RoutedEventArgs e)
    {
        await RunAsync(async token =>
        {
            var snapshot = ReadDraft();
            await Task.Run(() => store.SaveAsync(snapshot, token), token);
            await RefreshAsync(token);
            Detail.Text = "已保存新快照。原始 OFP、用户名和账号编号未保存。";
        });
    }

    private void Apply(object sender, RoutedEventArgs e)
    {
        try { Selected = ReadDraft(); }
        catch (ArgumentException ex) { Detail.Text = ex.Message; return; }
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        lifetime.Cancel();
        lifetime.Dispose();
        base.OnClosed(e);
    }
}
