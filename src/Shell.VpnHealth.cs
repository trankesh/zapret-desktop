using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ZapretDesktop
{
    internal sealed class VpnHealth
    {
        VpnNode active;
        long next;
        int failures;
        internal void Reset()
        {
            active=null; next=0; failures=0;
        }
        internal bool Due(VpnNode server,long now)
        {
            if (server==null) return false;
            if (active!=server) {
                active=server; next=now+120; failures=0;
                return false;
            }
            return now>=next;
        }
        internal bool Report(bool ok,long now)
        {
            failures=ok ? 0 : failures+1;
            bool recover=failures>=2;
            next=now+(ok ? 120 : recover ? 300 : 25);
            if (recover) failures=0;
            return recover;
        }
        internal static VpnNode[] Alternatives(VpnProfiles profiles,VpnNode live,Func<VpnNode,int> order)
        {
            var selected=profiles.Current;
            if (selected==null || live==null || live.Key!=selected.Key || !live.SameSettings(selected.Outbound)) return new VpnNode[0];
            return profiles.Candidates().Where(n=>n.Key!=live.Key && !n.SameSettings(live.Outbound))
                .OrderByDescending(n=>profiles.Favorites.Contains(n.Key)).ThenBy(order).Take(5).ToArray();
        }
    }

    public sealed partial class Shell
    {
        readonly VpnHealth vpnHealth=new VpnHealth();
        CancellationTokenSource checkingHealth;
        bool HealthIdle
        {
            get {
                return !preview && !windowClosed && !setupVisible && !busy && !editingVpn && !SweepLocked && !exitPending &&
                    !sessionEnding && !connectionChanging && !refreshInProgress && maintenance==null && latencyCheck==null &&
                    strategyOverlay==null && (trayMenu==null || !trayMenu.Visible);
            }
        }
        void TickVpnHealth()
        {
            if (!vpn.Running || !vpnProfiles.AutoRecover) {
                vpnHealth.Reset();
                if (checkingHealth!=null) checkingHealth.Cancel();
                return;
            }
            if (!HealthIdle || checkingHealth!=null || !vpnHealth.Due(vpn.ActiveNode,VpnTime.Now)) return;
            var ignored=CheckVpnHealth();
        }
        async Task CheckVpnHealth()
        {
            var stop=checkingHealth=new CancellationTokenSource();
            var token=stop.Token;
            var profile=vpnProfiles;
            var current=vpn.ActiveNode;
            Func<bool> unchanged=()=>!token.IsCancellationRequested && vpn.Running && current==vpn.ActiveNode && profile==vpnProfiles && HealthIdle;
            VpnNode next=null;
            try {
                int ms;
                try { ms=await vpn.CheckActive(token); }
                catch (InvalidOperationException) { ms=-1; }
                if (!unchanged()) return;
                verifiedDelays[current.Key]=ms;
                if (!vpnHealth.Report(ms>0,VpnTime.Now)) return;
                var others=VpnHealth.Alternatives(profile,current,LatencyOrder);
                if (others.Length>0) {
                    var values=await Task.Run(()=>VpnCore.TrialDelays(data,others,null,token,profile.GoogleProbe,profile.HeadProbe));
                    if (!unchanged()) return;
                    foreach (var value in values) verifiedDelays[value.Key]=value.Value;
                    next=VpnChoice.Fastest(others,values,null);
                }
                if (next==null && unchanged()) {
                    vpnNotice="Сервер дважды не ответил по HTTPS. Подходящей замены нет, текущий сервер сохранён.";
                    RedrawVpnSettings();
                    if (tray!=null) tray.ShowBalloonTip(4500,"Проверь VPN",vpnNotice,ToolTipIcon.Warning);
                }
            } catch (OperationCanceledException) { return; }
            catch {
                if (unchanged()) vpnHealth.Report(false,VpnTime.Now);
                return;
            } finally { checkingHealth=null; stop.Dispose(); }
            if (next==null || !unchanged()) return;
            await SelectVpnServer(next);
            if (tray!=null && !windowClosed && vpn.Running && vpn.ActiveNode==next)
                tray.ShowBalloonTip(4500,"VPN переключён","Новый сервер · "+ServerName(next),ToolTipIcon.Info);
        }
    }
}
