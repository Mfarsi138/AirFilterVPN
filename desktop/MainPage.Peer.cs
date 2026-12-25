namespace AirFilter;

public partial class MainPage
{
    private PeerLink? peerServer;
    private Label? pairingCode;
    private DateTime nextPeerCheck;
    private bool peerSearching;
    private bool peerPaused;
    private int peerMisses;

    private void AddPeerControls(VerticalStackLayout content)
    {
        pairingCode = Text("", Ink, 14, true);
        content.Children.Add(pairingCode);
        content.Children.Add(Text(T("AirFilter on both devices: connect to the same hotspot or USB network, then choose Connect to nearby AirFilter. Confirm the matching code the first time.",
            "اگر هر دو دستگاه AirFilter دارند، به هات‌اسپات یا شبکه USB یکسان وصل شو و اتصال به AirFilter نزدیک را بزن. بار اول کد یکسان را تأیید کن."), Quiet, 13));
        content.Children.Add(Action(T("Connect to nearby AirFilter", "اتصال به AirFilter نزدیک"), () =>
            WithProgressAsync(async () =>
            {
                if (vpn.IsConnected) throw new InvalidOperationException(T("Disconnect the current VPN first.", "ابتدا VPN فعلی را قطع کن."));
                if (sharing is not null) throw new InvalidOperationException(T("Turn off sharing on this receiving device first.", "ابتدا اشتراک VPN را روی دستگاه گیرنده خاموش کن."));
                peerPaused = false;
                await ConnectPeerAsync(manual: true);
            })));
        if (settings.PairedHost is not null)
        {
            content.Children.Add(Option(T("Automatically reconnect to paired device", "اتصال خودکار به دستگاه جفت‌شده"), settings.AutoPeer,
                enabled => { settings.AutoPeer = enabled; peerPaused = !enabled; nextPeerCheck = DateTime.MinValue; }));
            content.Children.Add(Action(T("Forget paired device", "فراموش کردن دستگاه جفت‌شده"), () =>
            {
                if (vpn.IsConnected) throw new InvalidOperationException(T("Disconnect the current VPN first.", "ابتدا VPN فعلی را قطع کن."));
                settings.PairedHost = null;
                settings.AutoPeer = false;
                settings.Save(settingsFile);
                BuildPage();
                return Task.CompletedTask;
            }));
        }
        if (sharing is null)
        {
            content.Children.Add(Action(T("Enable automatic sharing", "فعال‌کردن اشتراک خودکار"), async () =>
            {
                if (vpn.IsConnected) throw new InvalidOperationException(T("Disconnect the current VPN first.", "ابتدا VPN فعلی را قطع کن."));
                var addresses = VpnShare.LocalAddresses();
                var preferred = addresses.Where(entry => entry.Address == "192.168.137.1" ||
                    entry.Address == "192.168.43.1" || entry.Address == "192.168.42.129" ||
                    entry.Name.Contains("rndis", StringComparison.OrdinalIgnoreCase) ||
                    entry.Name.Contains("hotspot", StringComparison.OrdinalIgnoreCase) ||
                    entry.Name.StartsWith("ap", StringComparison.OrdinalIgnoreCase)).ToArray();
                var candidates = preferred.Length > 0 ? preferred : addresses;
                if (candidates.Length == 0) throw new InvalidOperationException(T("Turn on hotspot or USB tethering first.", "ابتدا هات‌اسپات یا USB tethering را روشن کن."));
                string address;
                if (candidates.Length == 1) address = candidates[0].Address;
                else
                {
                    var choices = candidates.Select(entry => entry.Name + " · " + entry.Address).ToArray();
                    var choice = await DisplayActionSheetAsync(T("Select the hotspot or USB network", "شبکهٔ هات‌اسپات یا USB را انتخاب کن"), T("Cancel", "لغو"), null, choices);
                    var index = Array.IndexOf(choices, choice);
                    if (index < 0) return;
                    address = candidates[index].Address;
                }
                sharing = VpnShare.Create(address, VpnShare.DefaultPort);
                BuildPage();
            }));
        }
        if (settings.PairingToken is not null)
            content.Children.Add(Action(T("Reset trusted receivers", "حذف اعتماد به دستگاه‌های گیرنده"), () =>
            {
                if (vpn.IsConnected) throw new InvalidOperationException(T("Disconnect first to reset receivers.", "برای حذف اعتماد ابتدا اتصال را قطع کن."));
                settings.PairingToken = null;
                settings.Save(settingsFile);
                if (sharing is { } share) sharing = VpnShare.Create(share.Address, share.Port);
                BuildPage();
                return Task.CompletedTask;
            }));
        UpdatePairingCode();
    }

    private void UpdatePairingCode()
    {
        if (pairingCode is null) return;
        pairingCode.IsVisible = peerServer is not null && connected;
        pairingCode.Text = peerServer is { } server ? T("Pairing code", "کد جفت‌سازی") + "  " + server.Code : "";
    }

    private void StartPeerServer(VpnShare share)
    {
        StopPeerServer();
        settings.PairingToken ??= PeerLink.NewToken();
        settings.Save(settingsFile);
        var certificate = PeerLink.Identity(Path.Combine(FileSystem.Current.AppDataDirectory, "peer-identity.pfx"));
        peerServer = new PeerLink(share, settings.PairingToken, certificate, remote =>
            MainThread.InvokeOnMainThreadAsync(() => DisplayAlertAsync(
                T("Allow nearby AirFilter?", "اجازه اتصال AirFilter نزدیک؟"),
                T("Allow the requesting device only if its displayed pairing code matches yours.", "فقط اگر کد نمایش‌داده‌شده در دستگاه درخواست‌کننده با کد این دستگاه یکی است، تأیید کن.") +
                "\n" + peerServer?.Code + "\n" + remote,
                T("Allow", "اجازه"), T("Decline", "رد"))));
        UpdatePairingCode();
    }

    private void StopPeerServer()
    {
        peerServer?.Dispose();
        peerServer = null;
        UpdatePairingCode();
    }

    private async Task ConnectPeerAsync(bool manual, DiscoveredAirFilter? known = null)
    {
        var trust = settings.PairedHost;
        var found = known is not null ? new[] { known } :
            await PeerLink.DiscoverAsync(PeerLink.GatewayCandidates(trust?.Address), trust?.Fingerprint);
        if (found.Length == 0 && manual && trust is not null)
        {
            found = await PeerLink.DiscoverAsync(PeerLink.GatewayCandidates(trust.Address));
            trust = null;
        }
        if (found.Length == 0)
        {
            if (manual) throw new InvalidOperationException(T("No sharing AirFilter found on this hotspot or USB network.", "AirFilter اشتراک‌دهنده در این هات‌اسپات یا USB پیدا نشد."));
            return;
        }
        var host = found[0];
        if (found.Length > 1 && manual)
        {
            var labels = found.Select(item => "AirFilter · " + item.Code).ToArray();
            var choice = await DisplayActionSheetAsync(T("Nearby AirFilter devices", "دستگاه‌های AirFilter نزدیک"), T("Cancel", "لغو"), null, labels);
            var index = Array.IndexOf(labels, choice);
            if (index < 0) return;
            host = found[index];
        }
        if (trust is null)
        {
            if (!manual || !await DisplayAlertAsync(T("Confirm pairing code", "تأیید کد جفت‌سازی"),
                T("Check that the code on the sharing device matches:", "کد روی دستگاه اشتراک‌دهنده را بررسی کن:") + "\n" + host.Code,
                T("Connect", "اتصال"), T("Cancel", "لغو"))) return;
        }
        PeerConnection connection;
        try { connection = await PeerLink.ConnectAsync(host, trust); }
        catch (InvalidOperationException) when (trust is not null) { peerPaused = true; throw; }
        settings.PairedHost = connection.Trust;
        if (trust is null) settings.AutoPeer = true;
        settings.Save(settingsFile);
        peerPaused = false;
        peerMisses = 0;
        try { await StartVpnAsync(Profiles.FromPeer(connection.Share), shareManually: false); }
        catch { peerPaused = true; throw; }
        BuildPage();
    }

    private async Task<bool> MonitorPeerAsync()
    {
        if (closing || busy || peerSearching || DateTime.UtcNow < nextPeerCheck || settings.PairedHost is not { } trust ||
            sharing is not null || !windowVisible) return false;
        var receiving = activeProfile?.Protocol == "socks" && vpn.IsConnected;
        if (!receiving && (vpn.IsConnected || !settings.AutoPeer || peerPaused)) return false;
        peerSearching = true;
        nextPeerCheck = DateTime.UtcNow.AddSeconds(12);
        try
        {
            var found = await PeerLink.DiscoverAsync(PeerLink.GatewayCandidates(trust.Address), trust.Fingerprint);
            if (closing || busy || settings.PairedHost != trust || sharing is not null) return false;
            if (receiving)
            {
                if (found.Any(item => item.Address == trust.Address)) { peerMisses = 0; return false; }
                if (++peerMisses < 2) return false;
                await WithProgressAsync(StopVpnAsync);
                peerPaused = !settings.AutoPeer;
                return true;
            }
            if (found.Length == 0 || vpn.IsConnected || peerPaused || !settings.AutoPeer) return false;
            await WithProgressAsync(() => ConnectPeerAsync(manual: false, known: found[0]));
            return true;
        }
        finally { peerSearching = false; }
    }
}