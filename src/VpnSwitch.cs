using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace ZapretDesktop
{
    // One long-lived tunnel routes to one of two private SOCKS endpoints. The inactive
    // slot is prepared and checked before touching the selected outbound or the profile.
    internal sealed class VpnSelector : IDisposable
    {
        internal readonly int[] Ports=new int[2];
        internal readonly string[] Passwords={Secret(),Secret()};
        internal readonly int Controller;
        internal readonly string Token=Secret();
        internal readonly string[] Tags={"slot-a","slot-b"};
        internal int Active;
        readonly HttpClient client;
        internal readonly VpnApplicationRelay[] Relays;
        internal readonly bool Combined,SplitApplications;
        internal VpnSelector() : this(null) {}
        internal VpnSelector(ApplicationRoutes apps)
        {
            Combined=apps!=null;
            SplitApplications=Combined && apps.Count!=0;
            // A SOCKS listener binds TCP and UDP. A free TCP port may already be
            // occupied by another program on UDP, especially on a busy machine.
            var reserved=new List<Socket>();
            try {
                for (int i=0;i<3;i++) {
                    int port=ReserveLoopback(reserved,i<2);
                    if (i<2) Ports[i]=port; else Controller=port;
                }
                var relays=new List<VpnApplicationRelay>();
                if (SplitApplications) {
                    foreach (var mode in new[]{RouteMode.Exclude,RouteMode.Zapret})
                        if (apps.Has(mode)) relays.Add(new VpnApplicationRelay(mode,ReserveLoopback(reserved,true)));
                }
                Relays=relays.ToArray();
            } finally { foreach (var socket in reserved) socket.Dispose(); }
            client=new HttpClient(new HttpClientHandler { UseProxy=false,AllowAutoRedirect=false,UseCookies=false }) {
                BaseAddress=new Uri("http://127.0.0.1:"+Controller+"/proxies/"),
                Timeout=TimeSpan.FromSeconds(9),MaxResponseContentBufferSize=65536
            };
            client.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",Token);
        }

        internal static int ReserveLoopback(List<Socket> sockets,bool both)
        {
            for (int i=0;i<24;i++) {
                var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
                sockets.Add(socket);
                socket.ExclusiveAddressUse=true;
                socket.Bind(new IPEndPoint(IPAddress.Loopback,0));
                var endpoint=(IPEndPoint)socket.LocalEndPoint;
                if (both) {
                    var udp=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);
                    sockets.Add(udp);
                    udp.ExclusiveAddressUse=true;
                    try { udp.Bind(endpoint); }
                    catch (SocketException) { continue; }
                }
                return endpoint.Port;
            }
            throw new InvalidOperationException("Не удалось подобрать свободный локальный порт VPN.");
        }
        internal static string Secret()
        {
            byte[] random=new byte[32];
            using (var rng=RandomNumberGenerator.Create()) rng.GetBytes(random);
            return BitConverter.ToString(random).Replace("-","");
        }
        internal Task<int> Test(int slot,Uri target,bool head,CancellationToken token)
        {
            return VpnHttpProbe.Measure(Ports[slot],"client",Passwords[slot],target,head,token);
        }
        internal async Task Confirm(int slot,CancellationToken token)
        {
            using (var response=await client.GetAsync("vpn",token).ConfigureAwait(false)) {
                response.EnsureSuccessStatusCode();
                var result=VpnProfiles.Json.Deserialize<Map>(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                if (!String.Equals(result["now"],Tags[slot])) throw new InvalidOperationException("Ядро не подтвердило смену сервера.");
            }
        }
        internal async Task Select(int slot)
        {
            // Complete or roll back the commit even if the UI is being dismissed.
            using (var timeout=new CancellationTokenSource(3000))
            using (var json=new StringContent(VpnProfiles.Json.Serialize(new { name=Tags[slot] }),Encoding.UTF8,"application/json"))
            using (var response=await client.PutAsync("vpn",json,timeout.Token).ConfigureAwait(false)) {
                response.EnsureSuccessStatusCode();
                await Confirm(slot,timeout.Token).ConfigureAwait(false);
            }
        }
        public void Dispose() { client.Dispose(); }
    }

    internal static partial class VpnConfiguration
    {
        internal static string Worker(VpnNode node,int port,string password,bool localOnly)
        {
            if (node.NeedsXray) return VpnImport.XrayConfig(node,port,password);
            var config=new Map {
                {"log",new { level="info",timestamp=false }},
                {"inbounds",new[]{new {type="socks",listen="127.0.0.1",listen_port=port,users=new[]{new {username="client",password=password}}}}},
            };
            if ((string)node.Outbound["type"]=="wireguard")
                config["endpoints"]=new[]{VpnImport.WireGuardEndpoint(node.Outbound)};
            else config["outbounds"]=new[]{VpnImport.Sanitize(node.Outbound)};
            if (!localOnly) {
                config["dns"]=new {servers=new[]{new {type="https",tag="base",server="1.1.1.1"}}};
                config["route"]=new {auto_detect_interface=true,default_domain_resolver="base",final="vpn"};
            }
            return VpnProfiles.Json.Serialize(config);
        }

        internal static string Selector(VpnSelector slot,DomainRoutes routes,bool all,string workerPath,string xrayPath,int testPort)
        {
            var bridges=new Map[2];
            for (int i=0;i<2;i++) {
                bridges[i]=VpnImport.Bridge("loopback",slot.Ports[i],slot.Passwords[i]).Outbound;
                bridges[i]["tag"]=slot.Tags[i];
            }
            Map config;
            if (testPort>0) {
                // In-process integration lab. No system adapter, DNS handlers or route changes.
                var rules=new List<object>();
                if (slot.SplitApplications) routes.Apps.ApplyVpn(rules,new List<object>(),true);
                config=new Map {
                    {"log",new {level="info"}},
                    {"inbounds",new[]{new {type="mixed",listen="127.0.0.1",listen_port=testPort,users=new[]{new {username="lab",password=slot.Token}}}}},
                    {"route",new {rules=rules,final="vpn"}}
                };
            } else {
                var workers=new List<string> {xrayPath,workerPath};
                if (slot.SplitApplications) {
                    var path=Path.GetDirectoryName(workerPath);
                    workers.Add(Path.Combine(path,VpnApplicationRelay.DirectFile));
                    workers.Add(Path.Combine(path,VpnApplicationRelay.StrategyFile));
                }
                config=Tunnel(routes,all,workers.ToArray(),slot.Combined);
            }
            var outbounds=new List<object> {
                new {type="selector",tag="vpn",outbounds=slot.Tags,@default=slot.Tags[0],interrupt_exist_connections=true},
                bridges[0],bridges[1],new {type="direct",tag="direct"}
            };
            foreach (var relay in slot.Relays) outbounds.Add(relay.Outbound());
            config["outbounds"]=outbounds;
            config["experimental"]=LocalController(slot);
            return VpnProfiles.Json.Serialize(config);
        }
        internal static object LocalController(VpnSelector slot)
        {
            return new {clash_api=new {
                external_controller="127.0.0.1:"+slot.Controller,secret=slot.Token,
                access_control_allow_origin=new[]{"https://localhost.invalid"},access_control_allow_private_network=false
            }};
        }
    }

    internal sealed partial class VpnCore
    {
        VpnSelector selector;
        internal VpnNode ActiveNode { get; private set; }
        // A provider cannot inject its own test URL into a subscription.
        static readonly Uri Cloudflare=new Uri("https://cp.cloudflare.com/generate_204");
        static readonly Uri Google=new Uri("https://www.gstatic.com/generate_204");
        internal static Uri ProbeUrl(bool google) { return google ? Google : Cloudflare; }
        bool useGoogle,useHead;
        internal void SelectProbe(bool google,bool head=false)
        {
            if (google!=useGoogle || head!=useHead) { useGoogle=google; useHead=head; LastCheck=0; }
        }
        internal int LastCheck { get; private set; }
        internal readonly System.Diagnostics.Stopwatch Session=new System.Diagnostics.Stopwatch();

        async Task<VpnCore> PrepareWorker(VpnNode node,int slot,bool localOnly,CancellationToken token)
        {
            var worker=selector.SplitApplications && !node.NeedsXray ?
                new VpnCore(DataRoot,VpnApplicationRelay.DirectFile) : new VpnCore(DataRoot,node.NeedsXray);
            try {
                string json=VpnConfiguration.Worker(node,selector.Ports[slot],selector.Passwords[slot],localOnly);
                await worker.Launch(node.Name,json,token);
                return worker;
            } catch { worker.Dispose(); throw; }
        }

        async Task StartSelector(VpnNode node,DomainRoutes routes,bool all,CancellationToken token,int testPort,bool combined)
        {
            selector=new VpnSelector(combined ? routes.Apps : null);
            // The direct relay and the transport can use the same verified file.
            // Finish extraction once before starting the transport.
            await StartApplicationRelays(selector,testPort>0,token);
            helper=await PrepareWorker(node,0,testPort>0,token);
            var control=selector;
            string config=await Task.Run(()=>VpnConfiguration.Selector(control,routes,all,file,Path.Combine(Path.GetDirectoryName(file),XrayFile),testPort),token);
            await Launch(node.Name,config,token);
            try { await selector.Confirm(0,token); }
            catch { token.ThrowIfCancellationRequested(); throw new InvalidOperationException("Не удалось проверить локальное управление туннелем."); }
            ActiveNode=node; LastCheck=0; Session.Restart();
        }

        internal bool RefreshName(VpnNode previous,VpnNode replacement)
        {
            // A rename or URL rotation may change the saved key even though the
            // actual connection is identical. Never relabel a changed connection.
            if (previous==null || replacement==null || !Running || ActiveNode==null ||
                ActiveNode.Key!=previous.Key || !ActiveNode.SameSettings(replacement.Outbound)) return false;
            ActiveNode=replacement; ActiveName=replacement.Name;
            return true;
        }

        internal async Task<int> CheckActive(CancellationToken token)
        {
            var control=selector;
            if (control==null || !Running) throw new InvalidOperationException("Сначала подключи VPN.");
            int value=await control.Test(control.Active,ProbeUrl(useGoogle),useHead,token);
            if (control==selector) LastCheck=value;
            return value;
        }

        internal Task<int> Switch(VpnNode next,Action persist,CancellationToken token)
        {
            return SwitchChecked(next,persist,null,token);
        }

        async Task<int> SwitchChecked(VpnNode next,Action persist,Func<int,string,Task<int>> localProbe,CancellationToken token)
        {
            var control=selector;
            if (control==null || !Running) throw new InvalidOperationException("Туннель уже отключён.");
            int slot=1-control.Active;
            VpnCore candidate=null;
            bool selecting=false;
            try {
              try {
                candidate=await PrepareWorker(next,slot,localProbe!=null,token);
                if (control!=selector || !Running) throw new InvalidOperationException();
                if (firewall!=null) {
                    var verified=new List<string>(ActiveEnginePaths()) {candidate.file};
                    firewall.SetEngines(verified);
                }
                int delay=localProbe==null ? await control.Test(slot,ProbeUrl(useGoogle),useHead,token) : await localProbe(control.Ports[slot],control.Passwords[slot]);
                token.ThrowIfCancellationRequested();
                if (control!=selector || !Running || !candidate.Running) throw new InvalidOperationException();
                selecting=true;
                await control.Select(slot);
                if (control!=selector || !Running || !candidate.Running) throw new InvalidOperationException();
                token.ThrowIfCancellationRequested();
                persist();
                var previous=helper;
                helper=candidate; candidate=null;
                control.Active=slot; ActiveNode=next; ActiveName=next.Name; LastCheck=delay;
                selecting=false;
                try { await previous.StopAsync(); } catch (InvalidOperationException) {}
                return delay;
              } catch (Exception) { /* C# 5 requires async rollback outside the catch. */ }
                if (selecting && control==selector) {
                    try { await control.Select(control.Active); }
                    catch {
                        StopChildren();
                        throw new InvalidOperationException(Locked ? "Туннель остановлен. Kill Switch блокирует сеть." :
                            "Не удалось восстановить прежний сервер. VPN отключён, трафик может идти напрямую.");
                    }
                }
                token.ThrowIfCancellationRequested();
                throw new InvalidOperationException(Running ? "Не удалось переключиться. Прежний сервер остаётся активным." :
                    "Соединение прервано. Проверь статус VPN на главной.");
            } finally {
                try { if (candidate!=null) candidate.Dispose(); }
                finally {
                    if (control==selector && firewall!=null && Running) {
                        try { firewall.SetEngines(ActiveEnginePaths()); }
                        catch {
                            StopChildren();
                            throw new InvalidOperationException("Не удалось обновить защиту VPN. Туннель остановлен. Kill Switch блокирует сеть.");
                        }
                    }
                }
            }
        }
    }
}
