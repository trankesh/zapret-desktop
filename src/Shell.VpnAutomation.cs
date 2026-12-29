using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace ZapretDesktop
{
    internal static class VpnChoice
    {
        internal static VpnNode Fastest(IEnumerable<VpnNode> nodes,IDictionary<string,int> values,string current)
        {
            return nodes.Where(n=>values.ContainsKey(n.Key) && values[n.Key]>0)
                .OrderBy(n=>values[n.Key]).ThenByDescending(n=>n.Key==current).FirstOrDefault();
        }
        internal static string Endpoint(VpnNode node,bool icmp)
        {
            return (icmp ? "icmp:" : "tcp:"+node.Outbound["server_port"]+":")+node.Outbound["server"];
        }
        internal static async Task<Dictionary<string,int>> Measure(VpnNode[] nodes,Func<VpnNode,CancellationToken,Task<int>> probe,
            Action<VpnNode,int> result,CancellationToken token,bool icmp=false)
        {
            var groups=nodes.GroupBy(n=>Endpoint(n,icmp),StringComparer.OrdinalIgnoreCase).ToArray();
            var results=new Dictionary<string,int>();
            int next=0;
            object sync=new object();
            Func<Task> runner=async ()=>{
                while (true) {
                    int i=Interlocked.Increment(ref next)-1;
                    if (i>=groups.Length || token.IsCancellationRequested) return;
                    int delay;
                    try { delay=await probe(groups[i].First(),token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { if (token.IsCancellationRequested) return; delay=-1; }
                    catch { delay=-1; }
                    lock (sync) {
                        if (token.IsCancellationRequested) return;
                        foreach (var n in groups[i]) {
                            results[n.Key]=delay;
                            if (result!=null) result(n,delay);
                        }
                    }
                }
            };
            await Task.WhenAll(Enumerable.Range(0,Math.Min(8,groups.Length)).Select(i=>runner())).ConfigureAwait(false);
            return results;
        }
    }

    public sealed partial class Shell
    {
        readonly Dictionary<string,int> verifiedDelays=new Dictionary<string,int>();
        string CheckHost { get { return VpnCore.ProbeUrl(vpnProfiles.GoogleProbe).Host; } }
        bool CheckThroughVpn { get { return vpnProfiles.ProxyPing || vpn.Running; } }
        string CheckMethod { get { return CheckThroughVpn ? (vpnProfiles.HeadProbe ? "HEAD" : "GET") :
            vpnProfiles.PingMethod==VpnPingMethod.Icmp ? "ICMP" : "TCP"; } }
        Dictionary<string,int> DisplayDelays { get { return CheckThroughVpn ? verifiedDelays : latencies; } }
        readonly Dictionary<string,string> subscriptionErrors=new Dictionary<string,string>();
        readonly Dictionary<string,long> retryRefresh=new Dictionary<string,long>();
        long nextSubscriptionTick;
        Task vpnPreparation;
        CancellationTokenSource maintenance;
        bool editingVpn, refreshInProgress;
        Action repaintServers;
        string pickerNotice;
        string switchingKey;
        int measured,totalMeasurements;
        readonly Dictionary<string,TextBlock> visibleDelays=new Dictionary<string,TextBlock>();
        HashSet<string> waitingDelays;
        Action flushDelays;
        WaveIndicator measurementWave;
        TextBlock measurementText;

        void ResetPickerView()
        {
            repaintServers=null; measurementWave=null; measurementText=null; visibleDelays.Clear();
            serverLimit=60; pickerNotice=null; showFavorites=false; showStrategyFavorites=false; serverFilter=null;
        }
        void PaintPicker()
        {
            if (repaintServers!=null && vpnPicker && !sheetClosing && !windowClosed) repaintServers();
        }
        string DelayCaption(VpnNode node)
        {
            if (node==null) return "";
            int ms;
            if (DisplayDelays.TryGetValue(node.Key,out ms)) return ms>0 ? ms+" мс" : "";
            return vpn.Running && vpn.LastCheck>0 ? vpn.LastCheck+" мс" : "";
        }
        void RedrawVpnSettings()
        {
            if (setupVisible || currentPage!="Settings" || settingsTab!=SettingsTab.Vpn || windowClosed || editingVpn) return;
            double offset=settingsScroll==null ? 0 : MouseScrolling.Offset(settingsScroll);
            Navigate("Settings");
            if (settingsScroll!=null) settingsScroll.ScrollToVerticalOffset(offset);
        }
        void CancelVpnBackground()
        {
            CancelLatency();
            if (maintenance!=null) maintenance.Cancel();
            if (checkingHealth!=null) checkingHealth.Cancel();
        }

        void BeginVpnPreparation()
        {
            if (preview || setupVisible || vpnError!=null || vpnProfiles.Sources.Count==0) return;
            if (!vpnProfiles.AutoRefresh && !vpnProfiles.AutoSelect && !vpnProfiles.PingOnLaunch) return;
            nextSubscriptionTick=VpnTime.Now+60;
            vpnPreparation=RunMaintenance(true);
        }
        async Task FinishVpnPreparation(CancellationToken token)
        {
            var work=vpnPreparation;
            if (work!=null && !work.IsCompleted) {
                var current=maintenance;
                if (await Task.WhenAny(work,Task.Delay(9000,token))!=work && current!=null && current==maintenance)
                    current.Cancel();
                token.ThrowIfCancellationRequested();
                await work;
            }
        }
        void TickSubscriptionUpdates()
        {
            if (preview || windowClosed || busy || SweepLocked || setupVisible || vpnError!=null || maintenance!=null ||
                !vpnProfiles.AutoRefresh || editingVpn || refreshInProgress || checkingHealth!=null || latencyCheck!=null || VpnTime.Now<nextSubscriptionTick) return;
            nextSubscriptionTick=VpnTime.Now+60;
            var ignored=RunMaintenance(false);
        }
        bool CanApply(CancellationToken token)
        {
            return !token.IsCancellationRequested && !windowClosed && !SweepLocked && !sessionEnding && !setupVisible && !editingVpn;
        }
        async Task RunMaintenance(bool startup)
        {
            if (maintenance!=null) return;
            var stop=maintenance=new CancellationTokenSource();
            var token=stop.Token;
            try {
                await Task.Yield();
                bool altered=false;
                if (vpnProfiles.AutoRefresh && CanApply(token)) {
                    long now=VpnTime.Now;
                    var selected=vpnProfiles.SourceOf(vpnProfiles.Selected);
                    var due=vpnProfiles.Sources.OrderByDescending(s=>s==selected).Where(s=>s.Due(now) && (!retryRefresh.ContainsKey(s.Url) || retryRefresh[s.Url]<=now)).Take(4).ToList();
                    if (due.Count!=0) {
                        refreshInProgress=true;
                        var work=due.Select(async source=>{
                            using (var limit=CancellationTokenSource.CreateLinkedTokenSource(token)) {
                                limit.CancelAfter(startup ? 6000 : 24000);
                                try {
                                    var next=await DownloadSource(source,limit.Token);
                                    limit.Token.ThrowIfCancellationRequested();
                                    if (!CanApply(token) || !vpnProfiles.AutoRefresh || !vpnProfiles.Sources.Contains(source)) return;
                                    CommitSubscription(source,next,false);
                                    altered=true;
                                } catch (Exception ex) {
                                    if (!CanApply(token) || !vpnProfiles.Sources.Contains(source)) return;
                                    RememberFailure(source,ex);
                                    altered=true;
                                }
                            }
                        });
                        await Task.WhenAll(work);
                        refreshInProgress=false;
                    }
                }
                if (!CanApply(token)) return;
                if (altered) { RedrawVpnSettings(); PaintPicker(); }
                if (!startup || !(vpnProfiles.PingOnLaunch || vpnProfiles.AutoSelect) || vpn.Engaged) return;
                var candidates=vpnProfiles.Candidates();
                var nodes=vpnProfiles.PingOnLaunch ? vpnProfiles.Sources.SelectMany(s=>s.Nodes).ToArray() : candidates;
                if (nodes.Length==0) return;
                await MeasureServers(nodes,vpnProfiles.AutoSelect ? candidates : null,token,true);
            } catch (OperationCanceledException) {}
            catch (Exception) { if (!windowClosed) AddLog("Не удалось выполнить фоновую проверку VPN. Сохранённые настройки доступны."); }
            finally {
                refreshInProgress=false;
                if (maintenance==stop) maintenance=null;
                stop.Dispose();
            }
        }
        void RememberFailure(VpnSubscription source,Exception error)
        {
            string reason=error is InvalidDataException ? error.Message : error is OperationCanceledException ? "Сервер не ответил вовремя." : "Обновление не удалось.";
            retryRefresh[source.Url]=VpnTime.Now+900;
            subscriptionErrors[source.Url]=reason+" Сохранена прежняя версия.";
        }

        Task<VpnSubscription> DownloadSource(VpnSubscription item,CancellationToken token)
        {
            return VpnImport.Read(item.Url,item.Alias ?? item.Name,token,item.SendHwid ? vpnProfiles.DeviceId(new Uri(item.Url)) : null,item.Format,item.ResponseFormat);
        }
        void CommitSubscription(VpnSubscription previous,VpnSubscription next,bool manual)
        {
            var old=vpnProfiles.Current;
            if (previous!=null) next.Interval=previous.Interval;
            bool replacingSelection=old!=null && previous!=null && previous.Index.ContainsKey(old.Key);
            UpdateVpn(p=>{
                p.Replace(previous,next);
                if (previous==null && p.Sources.Count==1) p.Selected=next.Nodes[0].Key;
            },true);
            var current=vpnProfiles.Current;
            if (replacingSelection && current!=null && old.Key!=current.Key && current.SameSettings(old.Outbound)) {
                int value;
                if (latencies.TryGetValue(old.Key,out value)) latencies[current.Key]=value;
                if (verifiedDelays.TryGetValue(old.Key,out value)) verifiedDelays[current.Key]=value;
            }
            if (replacingSelection && vpn.RefreshName(old,current)) RefreshVpn();
            if (previous!=null && previous.Url!=null) { subscriptionErrors.Remove(previous.Url); retryRefresh.Remove(previous.Url); }
            if (next.Url!=null) { subscriptionErrors.Remove(next.Url); retryRefresh.Remove(next.Url); }
            if (previous!=null) {
                foreach (var n in previous.Nodes)
                    if (!next.Index.ContainsKey(n.Key) || !next.Index[n.Key].SameSettings(n.Outbound)) {
                        latencies.Remove(n.Key); verifiedDelays.Remove(n.Key);
                    }
            }
            if (replacingSelection && current==null)
                vpnNotice=vpn.Running ? "Сервер удалён из подписки. Он работает до отключения. Выбери новый сервер." :
                    "Сервер удалён из подписки. Выбери другой.";
            else if (vpn.Running && vpnProfiles.Current!=null && !vpn.ActiveNode.SameSettings(vpnProfiles.Current.Outbound))
                vpnNotice="Сервер обновился. Выбери его повторно для применения новых параметров.";
            else if (manual) vpnNotice="Готово · серверов "+next.Nodes.Count;
        }

        async Task ImportSubscription(string input,string name,VpnSubscription previous,CancellationToken token,bool send=false,string format=null,VpnSubscription replace=null)
        {
            CancelVpnBackground();
            input=VpnImport.Unwrap(input);
            VpnSubscription next;
            if (previous!=null) {
                try { next=await DownloadSource(previous,token); }
                catch (Exception e) {
                    RememberFailure(previous,e); RedrawVpnSettings();
                    throw;
                }
            } else {
                previous=vpnProfiles.ImportTarget(replace,input);
                if (replace==null && previous!=null && String.IsNullOrWhiteSpace(name)) name=previous.Alias ?? previous.Name;
                Uri uri; string id=null;
                if (send && VpnImport.TryHttps(input,out uri)) {
                    if (String.IsNullOrEmpty(vpnProfiles.DeviceSeed)) UpdateVpn(p=>p.EnsureSeed(),true);
                    id=vpnProfiles.DeviceId(uri);
                }
                next=await VpnImport.Read(input,name,token,id,format);
            }
            token.ThrowIfCancellationRequested();
            if (windowClosed) return;
            if (setupVisible && settings.ConnectionMode==null) { settings.ConnectionMode=ChosenMode; Save(); }
            CommitSubscription(previous,next,true);
            if (!setupVisible && previous==null && vpnProfiles.Sources.Count==1 && settings.ConnectionMode==null) { settings.ConnectionMode="Both"; Save(); }
            if (setupVisible) RenderSetup();
            else { RedrawVpnSettings(); PaintPicker(); }
        }

        async Task RefreshSubscriptions(CancellationToken token)
        {
            CancelVpnBackground();
            var sources=vpnProfiles.Sources.Where(s=>s.Url!=null).ToArray();
            int success=0;
            using (var slots=new SemaphoreSlim(3)) {
                await Task.WhenAll(sources.Select(async item=>{
                    await slots.WaitAsync(token);
                    try {
                        var next=await DownloadSource(item,token);
                        token.ThrowIfCancellationRequested();
                        if (vpnProfiles.Sources.Contains(item)) { CommitSubscription(item,next,false); success++; }
                    } catch (Exception e) { token.ThrowIfCancellationRequested(); RememberFailure(item,e); }
                    finally { slots.Release(); }
                }));
            }
            vpnNotice="Обновлено подписок · "+success+" из "+sources.Length;
            RedrawVpnSettings(); PaintPicker();
        }

        async Task MeasureServers(VpnNode[] nodes,VpnNode[] chooseFrom,CancellationToken parent,bool startup=false)
        {
            if (preview || nodes.Length==0 || vpn.Locked && !vpn.Running || parent.IsCancellationRequested) return;
            bool live=vpn.Running, through=CheckThroughVpn;
            var target=DisplayDelays;
            VpnNode switchTo=null;
            CancelLatency();
            var source=latencyCheck=CancellationTokenSource.CreateLinkedTokenSource(parent);
            var token=source.Token;
            var snapshot=vpnProfiles;
            measured=0; totalMeasurements=nodes.Length;
            waitingDelays=new HashSet<string>(nodes.Select(n=>n.Key));
            var completed=new ConcurrentQueue<KeyValuePair<string,int>>();
            Action<VpnNode,int> report=(n,ms)=>completed.Enqueue(new KeyValuePair<string,int>(n.Key,ms));
            // Paint only changed counters, at most ten times per second. Sorting
            // while a user is pointing at a row could select the wrong server.
            Action flush=()=>{
                if (latencyCheck!=source || windowClosed || live!=vpn.Running || token.IsCancellationRequested || through!=CheckThroughVpn) return;
                int before=measured;
                KeyValuePair<string,int> result;
                while (completed.TryDequeue(out result)) {
                    if (!waitingDelays.Remove(result.Key)) continue;
                    target[result.Key]=result.Value;
                    TextBlock label;
                    if (visibleDelays.TryGetValue(result.Key,out label)) ShowDelay(label,result.Value,through,false);
                    measured++;
                }
                if (before==measured) return;
                if (measurementText!=null) measurementText.Text=measured+" / "+totalMeasurements;
                if (measurementWave!=null) measurementWave.MoveTo(100.0*measured/totalMeasurements);
            };
            flushDelays=flush;
            var updates=new System.Windows.Threading.DispatcherTimer {Interval=TimeSpan.FromMilliseconds(100)};
            updates.Tick+=(s,e)=>flush(); updates.Start();
            pickerNotice=null;
            try {
                PaintPicker();
                using (var budget=CancellationTokenSource.CreateLinkedTokenSource(token)) {
                    if (startup) budget.CancelAfter(8500);
                    var values=through ? await Task.Run(()=>VpnCore.TrialDelays(data,nodes,report,budget.Token,snapshot.GoogleProbe,snapshot.HeadProbe)) :
                        await VpnChoice.Measure(nodes,(node,t)=>ServerLatency.Measure(node,t,snapshot.PingMethod==VpnPingMethod.Icmp),
                            report,budget.Token,snapshot.PingMethod==VpnPingMethod.Icmp);
                    flush();
                    if (!CanApply(token) || live!=vpn.Running || through!=CheckThroughVpn) return;
                    if (chooseFrom!=null && snapshot==vpnProfiles && (!startup || vpnProfiles.AutoSelect)) {
                        var best=VpnChoice.Fastest(chooseFrom,values,vpnProfiles.Selected);
                        if (best!=null) {
                            if (live) {
                                if (vpn.ActiveNode.Key!=best.Key || !best.SameSettings(vpn.ActiveNode.Outbound)) switchTo=best;
                                else pickerNotice="Активный сервер уже самый быстрый";
                            } else {
                                UpdateVpn(p=>p.Selected=best.Key);
                                pickerNotice="Выбран быстрый сервер · "+values[best.Key]+" мс";
                            }
                        } else pickerNotice="Нет ответа. Выбор сохранён.";
                    } else pickerNotice=values.Count==0 ? "Ответов пока нет" : "Проверено "+values.Count+" · ответили "+values.Count(x=>x.Value>0);
                    RefreshVpn();
                }
            } catch (OperationCanceledException) {}
            catch { if (source==latencyCheck) pickerNotice="Не удалось завершить проверку."; }
            finally {
                updates.Stop();
                if (source==latencyCheck) { latencyCheck=null; waitingDelays=null; flushDelays=null; PaintPicker(); }
                source.Dispose();
            }
            if (switchTo!=null && live && vpn.Running && !token.IsCancellationRequested && !windowClosed && !busy)
                await SelectVpnServer(switchTo);
        }

        async Task SelectVpnServer(VpnNode node)
        {
            if (busy || SweepLocked || preview || vpn.Locked && !vpn.Running || editingVpn) return;
            var source=vpnProfiles.SourceOf(node.Key);
            if (source==null || !source.Index[node.Key].SameSettings(node.Outbound)) {
                pickerNotice="Профиль обновился. Выбери сервер ещё раз."; PaintPicker(); return;
            }
            CancelVpnBackground();
            if (!vpn.Running) {
                try { UpdateVpn(p=>p.Selected=node.Key); pickerNotice=vpnNotice=null; }
                catch { pickerNotice="Не удалось сохранить выбор."; }
                PaintPicker(); RedrawVpnSettings(); return;
            }
            if (vpn.ActiveNode.Key==node.Key && vpn.ActiveNode.SameSettings(node.Outbound)) {
                pickerNotice="Этот сервер уже активен."; PaintPicker(); return;
            }
            await Guard(async token=>{
                switchingKey=node.Key;
                pickerNotice="Проверяем новый сервер…"; PaintPicker();
                try {
                    var updated=vpnProfiles.Copy(); updated.Selected=node.Key;
                    int delay=await vpn.Switch(node,()=>updated.Save(data),token);
                    vpnProfiles=updated;
                    verifiedDelays[node.Key]=delay;
                    vpnNotice=null;
                    pickerNotice="Сервер сменён · "+delay+" мс через VPN";
                } catch (InvalidOperationException e) { pickerNotice=e.Message; vpnNotice=e.Message; }
                catch { pickerNotice="Не удалось сменить сервер."; }
                finally { switchingKey=null; }
            },true);
            PaintPicker(); RedrawVpnSettings();
        }
    }
}
