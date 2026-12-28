using System.Text;
using System.Text.Json;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Wanwei;

// Ordinary visible consent flow. No debug bootstrap, USB preauthorization,
// credentials in process arguments, clipboard writes, or automatic OFFER acceptance.
internal sealed class LocalWifiUserWindow : Window
{
    internal static bool RestartRequired { get; private set; }
    private readonly string reportDirectory;
    private readonly P0Identity identity;
    private readonly TextBox joinCode = Input("LocalWifiJoinCode", false);
    private readonly TextBox confirmation = Input("LocalWifiConfirmationCode", true);
    private readonly TextBox port = Input("LocalWifiPhonePort", false);
    private readonly Button connect = Button("核对并连接手机", "LocalWifiConnect");
    private readonly Button send = Button("发送测试文件", "LocalWifiSend");
    private readonly Button receive = Button("接收测试文件", "LocalWifiReceive");
    private readonly Button cancel = Button("取消本次传输", "LocalWifiCancelTransfer");
    private readonly Button end = Button("结束并恢复原网络", "LocalWifiEnd");
    private readonly Button accept = Button("接受本次 1 MiB 文件", "LocalWifiAcceptOffer");
    private readonly Button reject = Button("拒绝本次文件", "LocalWifiRejectOffer");
    private readonly TextBlock state = Label("请在手机创建临时直连，并将手机连接码输入下方。", 17);
    private readonly TextBlock details = Label("测试文件为程序生成的 1 MiB 数据；暂不支持选择自己的文件。", 13);
    private readonly TextBlock countdown = Label("尚未连接", 13);
    private readonly StackPanel offerPanel = new() { Visibility = Visibility.Collapsed };
    private readonly StackPanel joinConsentPanel = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock joinConsentText = Label("", 14);
    private LocalWifiOfferDecision? joinDecision;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private LocalWifiJoin? join;
    private LocalWifiClient? client;
    private P0Path? path;
    private CancellationTokenSource? sessionCancellation;
    private CancellationTokenSource? transferCancellation;
    private Task? joining;
    private Task? transferring;
    private Task? ending;
    private LocalWifiOfferDecision? offerDecision;
    private JsonElement? transferSnapshot;
    private LocalWifiConnectionAttributes? attributes;
    private LocalWifiRestoreSnapshot? restoration;
    private bool closeAfterEnd, closeAllowed, retryLocked, userAcceptedOffer, userRejectedOffer;
    private bool taskCleanupConfirmed = true;
    private string phase = "idle", role = "none";
    private string? errorCode;
    private string? taskDirectory;
    private readonly DateTimeOffset opened = DateTimeOffset.UtcNow;
    private readonly string windowRunId = Guid.NewGuid().ToString("N");
    private long sessionStartedTicks;
    private TimeSpan sessionBudget;

    internal LocalWifiUserWindow(string reportDirectory)
    {
        this.reportDirectory = reportDirectory;
        retryLocked = RestartRequired;
        P0Storage.EnsureSafeDirectory(reportDirectory);
        identity = P0Identity.Load();
        Title = "万维计划 · 临时直连互传";
        Width = 850; Height = 850; MinWidth = 720; MinHeight = 650;
        Background = new SolidColorBrush(Color.FromRgb(12, 19, 35)); Foreground = Brushes.White;
        FontFamily = new FontFamily("Microsoft YaHei UI");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        AutomationProperties.SetAutomationId(state, "LocalWifiState");
        AutomationProperties.SetAutomationId(details, "LocalWifiTransferDetails");
        AutomationProperties.SetAutomationId(countdown, "LocalWifiCountdown");
        var body = new StackPanel { Margin = new Thickness(28) };
        Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        body.Children.Add(Label("临时直连 · 测试文件", 26));
        body.Children.Add(Label("手机创建独立 Wi-Fi，电脑临时接入。原 Wi-Fi 可能暂停，结束后程序会尝试恢复。Wi-Fi 7 MLO 尚未验证。", 14));
        body.Children.Add(state); body.Children.Add(countdown);
        body.Children.Add(Label("1 · 手机连接码（仅本次使用，不保存）", 14)); body.Children.Add(joinCode); body.Children.Add(connect);
        joinConsentPanel.Children.Add(joinConsentText);
        var confirmJoin = Button("指纹一致，连接本次手机", "LocalWifiConfirmJoin");
        var rejectJoin = Button("取消本次连接", "LocalWifiCancelJoin");
        var joinChoices = new WrapPanel(); joinChoices.Children.Add(confirmJoin); joinChoices.Children.Add(rejectJoin);
        joinConsentPanel.Children.Add(joinChoices); body.Children.Add(joinConsentPanel);
        confirmJoin.Click += (_, _) => joinDecision?.TrySetResult(true);
        rejectJoin.Click += (_, _) => joinDecision?.TrySetResult(false);
        body.Children.Add(Label("2 · 将以下电脑确认码填入手机，再核对电脑完整指纹", 14)); body.Children.Add(confirmation);
        body.Children.Add(Label("电脑完整指纹：" + identity.Fingerprint, 13));
        body.Children.Add(Label("3 · 先在手机选择“等待接收”或“准备发送”，将手机显示的当前端口填入电脑", 14));
        port.Height = 34; port.AcceptsReturn = false; port.MaxLength = 5; port.Text = ""; body.Children.Add(port);
        var actions = new WrapPanel(); foreach (var button in new[] { send, receive, cancel, end }) actions.Children.Add(button); body.Children.Add(actions);
        offerPanel.Children.Add(Label("手机请求发送本次 1 MiB 测试文件。只有点击接受后才会保存。", 15));
        var choices = new WrapPanel(); choices.Children.Add(accept); choices.Children.Add(reject); offerPanel.Children.Add(choices); body.Children.Add(offerPanel);
        body.Children.Add(details);
        connect.Click += async (_, _) => { joining = JoinAsync(); Refresh(); try { await joining; } finally { joining = null; Refresh(); } };
        send.Click += async (_, _) => await BeginTransferAsync(false);
        receive.Click += async (_, _) => await BeginTransferAsync(true);
        cancel.Click += (_, _) => { RejectPendingOffer(); transferCancellation?.Cancel(); state.Text = "正在取消并清理本次传输…"; };
        end.Click += async (_, _) => await EndAsync();
        accept.Click += (_, _) => { if (offerDecision?.TrySetResult(true) == true) { userAcceptedOffer = true; offerPanel.Visibility = Visibility.Collapsed; Publish(); } };
        reject.Click += (_, _) => { if (offerDecision?.TrySetResult(false) == true) { userRejectedOffer = true; offerPanel.Visibility = Visibility.Collapsed; Publish(); } };
        timer.Tick += async (_, _) => {
            if (join is null) return;
            var remaining = sessionBudget - Stopwatch.GetElapsedTime(sessionStartedTicks);
            countdown.Text = "本次连接剩余 " + Math.Max(0, (int)remaining.TotalSeconds) + " 秒";
            if (sessionCancellation?.IsCancellationRequested == true || remaining <= TimeSpan.Zero || DateTimeOffset.UtcNow >= join.Deadline) await EndAsync();
        };
        Closing += (_, e) => {
            if (closeAllowed) return;
            e.Cancel = true; closeAfterEnd = true;
            // Leave the native Closing callback before any synchronous cleanup
            // path can invoke Close again.
            Dispatcher.BeginInvoke(new Action(async () => await EndAsync()));
        };
        Closed += (_, _) => { timer.Stop(); sessionCancellation?.Dispose(); transferCancellation?.Dispose(); identity.Dispose(); joinCode.Clear(); confirmation.Clear(); join?.ClearCredentials(); };
        Refresh(); Publish();
    }

    private async Task JoinAsync()
    {
        if (client is not null || join is not null || retryLocked) return;
        LocalWifiJoin? candidate = null;
        try
        {
            candidate = PairingTokens.ParseJoin(joinCode.Text, DateTimeOffset.UtcNow);
            using (var confirmationDeadline = new CancellationTokenSource(candidate.Deadline - DateTimeOffset.UtcNow))
            using (var decision = new LocalWifiOfferDecision(confirmationDeadline.Token))
            {
                joinDecision = decision;
                joinConsentText.Text = "请与手机核对完整指纹：\n" + candidate.PhonePin +
                    "\n连接可能暂停电脑原 Wi-Fi，结束后将尝试恢复。只有指纹一致才连接。";
                joinConsentPanel.Visibility = Visibility.Visible;
                phase = "awaiting_connection_confirmation"; state.Text = "请核对手机身份，再明确确认本次连接。"; Publish();
                bool approved;
                try { approved = await decision.Task; }
                finally { joinDecision = null; joinConsentPanel.Visibility = Visibility.Collapsed; joinConsentText.Text = ""; }
                if (!approved) { candidate.ClearCredentials(); phase = "idle"; state.Text = "本次未连接手机。"; Publish(); return; }
            }
            if (DateTimeOffset.UtcNow >= candidate.Deadline) throw new P0Exception("LOCAL_WIFI_PAIRING_CODE_EXPIRED");
            join = candidate; candidate = null; joinCode.Clear(); errorCode = null; restoration = null;
            phase = "connecting"; state.Text = "正在连接手机创建的临时 Wi-Fi…";
            sessionBudget = join.Deadline - DateTimeOffset.UtcNow;
            sessionStartedTicks = Stopwatch.GetTimestamp();
            sessionCancellation = new(); sessionCancellation.CancelAfter(sessionBudget); timer.Start(); Publish();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(sessionCancellation.Token);
            deadline.CancelAfter(TimeSpan.FromSeconds(25));
            client = await LocalWifiClient.ConnectAsync(join.Ssid, join.Passphrase, join.SecurityType, false, deadline.Token);
            join.ClearCredentials();
            path = await client.CreateTransferPathAsync(deadline.Token);
            attributes = await client.ReadAttributesAsync(deadline.Token);
            confirmation.Text = PairingTokens.Confirm(join, identity.Fingerprint, path.Local, path.Remote, path.PrefixLength!.Value);
            phase = "ready"; state.Text = "已连接。请在手机填入电脑确认码并核对指纹。";
            details.Text = "电脑发送：手机先等待接收；电脑接收：手机先准备发送。每次都填写手机当前端口。接收文件还需在本窗口明确接受。";
            Publish();
        }
        catch (LocalWifiClientException ex) { errorCode = ex.Code; restoration = ex.Restoration; await RestoreAfterJoinFailureAsync(); }
        catch (P0Exception ex) { errorCode = ex.Code; await RestoreAfterJoinFailureAsync(); }
        catch (OperationCanceledException) { errorCode = "LOCAL_WIFI_USER_CANCELLED_OR_EXPIRED"; await RestoreAfterJoinFailureAsync(); }
        catch { errorCode = "LOCAL_WIFI_USER_CONNECT_FAILED"; await RestoreAfterJoinFailureAsync(); }
        finally { candidate?.ClearCredentials(); join?.ClearCredentials(); Refresh(); }
    }

    private async Task RestoreAfterJoinFailureAsync()
    {
        if (client is not null) await RestoreClientAsync();
        else if (restoration is { Confirmed: false }) retryLocked = true;
        timer.Stop(); sessionCancellation?.Cancel(); sessionCancellation?.Dispose(); sessionCancellation = null;
        join?.ClearCredentials(); join = null; path = null; confirmation.Clear(); phase = "failed";
        state.Text = "连接未完成：" + errorCode + "。" + RestorationText(); Publish();
    }

    private async Task BeginTransferAsync(bool receiver)
    {
        if (client is null || path is null || join is null || transferring is not null || ending is not null || joining is not null || retryLocked) return;
        if (!LocalWifiUserPolicy.ValidPort(port.Text, out int remotePort)) { state.Text = "请填写手机当前显示的端口（1–65535）。"; return; }
        if (DateTimeOffset.UtcNow >= join.Deadline) { await EndAsync(); return; }
        role = receiver ? "receiver" : "sender"; phase = "transferring"; errorCode = null;
        userAcceptedOffer = userRejectedOffer = false; taskCleanupConfirmed = false; transferSnapshot = null;
        taskDirectory = Path.Combine(reportDirectory, "local-wifi-user-" + windowRunId, Guid.NewGuid().ToString("N"));
        transferCancellation = CancellationTokenSource.CreateLinkedTokenSource(sessionCancellation!.Token);
        transferCancellation.CancelAfter(TimeSpan.FromSeconds(45));
        var transfer = new P0Transfer(identity, taskDirectory, status => Dispatcher.Invoke(() => {
            transferSnapshot = JsonSerializer.SerializeToElement(status, ReportStore.Json);
            taskCleanupConfirmed = LocalWifiUserPolicy.CleanupConfirmed(status);
            state.Text = "本次" + (receiver ? "接收" : "发送") + "：" + status.State;
            details.Text = $"已传输 {status.Bytes:N0} / {P0Protocol.Size:N0} 字节；双方认证：{status.TlsProtocol ?? "等待中"}。";
            if (status.ErrorCode is not null) errorCode = status.ErrorCode;
            Publish();
        }));
        transferring = transfer.RunAsync(receiver, path, join.PhonePin, remotePort, ConfirmOfferAsync,
            transferCancellation.Token, operatorFixturePreauthorized: LocalWifiUserPolicy.OperatorFixturePreauthorized,
            portExchange: "visible_phone_port_after_explicit_pairing_codes",
            connectionMode: receiver ? P0ConnectionMode.OutboundReceiver : P0ConnectionMode.Default);
        Refresh(); Publish();
        try { await transferring; }
        catch (P0Exception ex) { errorCode = ex.Code; }
        catch (OperationCanceledException) { errorCode = "CANCELLED"; }
        catch { errorCode = "LOCAL_WIFI_USER_TRANSFER_FAILED"; }
        finally
        {
            RejectPendingOffer(); transferring = null; transferCancellation.Dispose(); transferCancellation = null;
            if (!taskCleanupConfirmed) { retryLocked = true; errorCode ??= "LOCAL_WIFI_USER_TASK_CLEANUP_UNCONFIRMED"; }
            phase = "ready"; Refresh(); Publish();
        }
        if (retryLocked || sessionCancellation?.IsCancellationRequested == true) await EndAsync();
    }

    private Task<bool> ConfirmOfferAsync(string peerPin, CancellationToken cancellation)
    {
        return Dispatcher.InvokeAsync(async () => {
            if (join is null || peerPin != join.PhonePin || cancellation.IsCancellationRequested || ending is not null) return false;
            using var decision = new LocalWifiOfferDecision(cancellation);
            offerDecision = decision; offerPanel.Visibility = Visibility.Visible;
            state.Text = "收到手机文件请求，请选择接受或拒绝。"; Publish();
            try { return await decision.Task; }
            finally { if (offerDecision == decision) { offerDecision = null; offerPanel.Visibility = Visibility.Collapsed; } }
        }).Task.Unwrap();
    }

    private void RejectPendingOffer() { offerDecision?.TrySetResult(false); offerPanel.Visibility = Visibility.Collapsed; }
    private async Task EndAsync()
    {
        if (ending is not null) { await ending; return; }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ending = completion.Task; Refresh();
        try { await FinishAsync(); }
        finally
        {
            ending = null; completion.TrySetResult(); Refresh();
            if (closeAfterEnd && !closeAllowed) { closeAllowed = true; _ = Dispatcher.BeginInvoke(new Action(Close)); }
        }
    }
    private async Task FinishAsync()
    {
        try
        {
            phase = "ending"; state.Text = "正在结束本次任务并恢复原网络…"; timer.Stop(); RejectPendingOffer();
            joinDecision?.TrySetResult(false);
            sessionCancellation?.Cancel(); transferCancellation?.Cancel(); Publish();
            if (joining is not null) { try { await joining; } catch { } }
            if (transferring is not null) { try { await transferring; } catch { } }
            await RestoreClientAsync();
            path = null; join?.ClearCredentials(); join = null; joinCode.Clear(); confirmation.Clear(); port.Clear();
            sessionCancellation?.Dispose(); sessionCancellation = null;
            phase = retryLocked ? "cleanup_unconfirmed" : "ended";
            state.Text = RestorationText(); Publish();
        }
        finally { timer.Stop(); }
    }
    private async Task RestoreClientAsync()
    {
        if (client is null) return;
        var owned = client;
        try { restoration = await owned.RestoreAsync(); }
        catch { retryLocked = true; errorCode ??= "LOCAL_WIFI_USER_RESTORE_FAILED"; }
        try { await owned.DisposeAsync(); }
        catch { retryLocked = true; errorCode ??= "LOCAL_WIFI_USER_DISPOSE_FAILED"; }
        if (restoration?.Confirmed != true) retryLocked = true;
        client = null;
    }
    private string RestorationText() => retryLocked ? "清理或原网络恢复尚未确认；请检查 Wi-Fi，并关闭重开程序后再试。" :
        restoration is { Confirmed: true } ? "本次连接已结束，原 Wi-Fi 已恢复。" : "本次连接已结束。";
    private void Refresh()
    {
        if (retryLocked) RestartRequired = true;
        bool busy = joining is not null || transferring is not null || ending is not null;
        connect.IsEnabled = !busy && client is null && !retryLocked;
        joinCode.IsReadOnly = busy || client is not null || retryLocked;
        send.IsEnabled = receive.IsEnabled = !busy && client is not null && !retryLocked;
        port.IsReadOnly = busy || client is null;
        cancel.IsEnabled = transferring is not null && ending is null;
        end.IsEnabled = ending is null && (client is not null || joining is not null);
    }
    private void Publish()
    {
        // All fields are sampled on this window's dispatcher. Tokens, Wi-Fi
        // credentials, SSID and source UI text are deliberately absent.
        try
        {
            var report = new { schema = "wanwei.windows.local-wifi-user/1", runId = windowRunId, openedAtUtc = opened,
                updatedAtUtc = DateTimeOffset.UtcNow, phase, role, sessionId = join?.SessionId,
                deadlineUtc = join?.ExpiresAtUtc, windowsPin = identity.Fingerprint, phonePin = join?.PhonePin,
                localAddress = path?.Local.ToString(), remoteAddress = path?.Remote.ToString(), prefixLength = path?.PrefixLength,
                operatorFixturePreauthorized = false, preauthorizationSource = "none", visibleUserFlow = true,
                userAcceptedOffer, userRejectedOffer, taskCleanupConfirmed, retryLocked, errorCode,
                task = transferSnapshot, taskDirectory, attributes, restoration,
                credentialsPersistedByApplication = false, pairingTokensPersistedByApplication = false,
                sharedRouterUsed = false, mloActualConnectionVerified = false, continuousInternetTested = false };
            string file = Path.Combine(reportDirectory, "local-wifi-user-status.json"), temp = file + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(report, ReportStore.Json), new UTF8Encoding(false));
            File.Move(temp, file, true);
        }
        catch { errorCode ??= "LOCAL_WIFI_USER_REPORT_FAILED"; }
    }
    private static TextBlock Label(string text, double size) => new() { Text = text, FontSize = size, Foreground = Brushes.White,
        TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 6) };
    private static TextBox Input(string id, bool readOnly)
    {
        var input = new TextBox { IsReadOnly = readOnly, Height = 85, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 3, 0, 8), FontSize = 13,
            IsUndoEnabled = false, MaxLength = PairingTokens.MaxTokenCharacters };
        SpellCheck.SetIsEnabled(input, false); AutomationProperties.SetAutomationId(input, id); return input;
    }
    private static Button Button(string text, string id)
    {
        var button = new Button { Content = text, Padding = new Thickness(16, 10, 16, 10), Margin = new Thickness(0, 4, 10, 8), FontSize = 14 };
        AutomationProperties.SetAutomationId(button, id); return button;
    }
}

internal static class LocalWifiUserPolicy
{
    internal const bool OperatorFixturePreauthorized = false;
    internal static bool CleanupConfirmed(P0TransferStatus status) => status.CleanupFinished &&
        status.SocketClosed && status.TemporaryFileCleanupConfirmed && status.RendezvousControlClosed != false;
    internal static bool ValidPort(string text, out int port) => int.TryParse(text, System.Globalization.NumberStyles.None,
        System.Globalization.CultureInfo.InvariantCulture, out port) && port is >= 1 and <= 65535;
}

internal sealed class LocalWifiOfferDecision : IDisposable
{
    private readonly TaskCompletionSource<bool> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationToken cancellation;
    private readonly CancellationTokenRegistration registration;
    internal LocalWifiOfferDecision(CancellationToken cancellation)
    {
        this.cancellation = cancellation;
        registration = cancellation.Register(() => completion.TrySetResult(false));
    }
    internal Task<bool> Task => completion.Task;
    internal bool TrySetResult(bool accepted)
    {
        if (accepted && cancellation.IsCancellationRequested) { completion.TrySetResult(false); return false; }
        return completion.TrySetResult(accepted);
    }
    public void Dispose() { completion.TrySetResult(false); registration.Dispose(); }
}
