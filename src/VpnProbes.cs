using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace ZapretDesktop
{
    // One temporary group of outbounds for end-to-end latency tests. It has no
    // TUN, system proxy, firewall changes or access to the live VPN selector.
    internal static partial class VpnConfiguration
    {
        internal static string TrialTag(int index) { return "test-"+index; }
        internal static string[] Trial(VpnSelector api,VpnNode[] nodes,bool local)
        {
            var outbounds=new List<Map>(); var endpoints=new List<Map>();
            var listeners=new List<Map>(); var relays=new List<Map>(); var routing=new List<object>();
            var reservations=new List<Socket>();
            var users=new List<object>();
            var routes=new List<object>();
            try {
                for (int i=0;i<nodes.Length;i++) {
                    var n=nodes[i];
                    string tag=TrialTag(i);
                    users.Add(new { username=tag,password=api.Passwords[0] });
                    var rule=new Map {
                        {"inbound","measure"},{"auth_user",tag},{"network","tcp"},{"port",local ? 19998 : 443},
                        {"action","route"},{"outbound",tag}
                    };
                    if (local) rule["ip_cidr"]=new[]{"127.0.0.1/32"};
                    else rule["domain"]=new[]{VpnCore.ProbeUrl(false).Host,VpnCore.ProbeUrl(true).Host};
                    routes.Add(rule);
                    Map outbound;
                    if (n.NeedsXray) {
                        int port=VpnSelector.ReserveLoopback(reservations,true);
                        while (port==api.Ports[0]) port=VpnSelector.ReserveLoopback(reservations,true);
                        string password=VpnSelector.Secret();
                        var config=VpnProfiles.Json.DeserializeObject(VpnImport.XrayConfig(n,port,password)) as Map;
                        var input=(Map)((object[])config["inbounds"])[0];
                        var remote=(Map)((object[])config["outbounds"])[0];
                        input["tag"]=tag; remote["tag"]=tag;
                        listeners.Add(input); relays.Add(remote);
                        routing.Add(new {type="field",inboundTag=new[]{tag},outboundTag=tag});
                        outbound=VpnImport.Bridge("private",port,password).Outbound;
                    } else if ((string)n.Outbound["type"]=="wireguard") {
                        var endpoint=VpnImport.WireGuardEndpoint(n.Outbound); endpoint["tag"]=tag; endpoints.Add(endpoint);
                        continue;
                    } else outbound=VpnImport.Sanitize(n.Outbound);
                    outbound["tag"]=tag;
                    outbounds.Add(outbound);
                }
                // One authenticated SOCKS entrance per batch. One user per actual
                // profile, including different keys at the same host and port.
                routes.Add(new {action="reject"});
                var router=new Map { {"rules",routes} };
                var main=new Map {
                    {"log",new { level="info" }},{"outbounds",outbounds},{"endpoints",endpoints},
                    {"inbounds",new[]{new {type="socks",tag="measure",listen="127.0.0.1",listen_port=api.Ports[0],users=users}}},
                    {"route",router}
                };
                if (!local) {
                    main["dns"]=new {servers=new[]{new {type="https",tag="base",server="1.1.1.1"}}};
                    router["auto_detect_interface"]=true; router["default_domain_resolver"]="base";
                }
                string helper=null;
                if (listeners.Count!=0) {
                    var xray=new Map {
                        {"log",new {loglevel="warning"}},{"inbounds",listeners},{"outbounds",relays},{"routing",new{rules=routing}}
                    };
                    if (!local) xray["dns"]=new {servers=new[]{"https+local://1.1.1.1/dns-query"}};
                    helper=VpnProfiles.Json.Serialize(xray);
                }
                return new[]{VpnProfiles.Json.Serialize(main),helper};
            } finally { foreach (var socket in reservations) socket.Dispose(); }
        }
    }

    internal sealed partial class VpnCore
    {
        async Task StartTrial(VpnNode[] nodes,bool local,CancellationToken cancel)
        {
            selector=new VpnSelector();
            string[] configs=VpnConfiguration.Trial(selector,nodes,local);
            if (configs[1]!=null) {
                helper=new VpnCore(Path.GetDirectoryName(Path.GetDirectoryName(file)),true);
                await helper.Launch("Xray",configs[1],cancel).ConfigureAwait(false);
            }
            await Launch("HTTPS",configs[0],cancel).ConfigureAwait(false);
        }

        static bool PublicTrial(VpnNode node)
        {
            IPAddress ip;
            var host=((string)node.Outbound["server"]).TrimEnd('.');
            if (IPAddress.TryParse(host,out ip)) return ServerLatency.Public(ip);
            return host.Contains(".") && !host.EndsWith(".localhost",StringComparison.OrdinalIgnoreCase) && !host.EndsWith(".local",StringComparison.OrdinalIgnoreCase);
        }
        // Keep requests bounded. Batch startup amortizes the signed archive and
        // process cost; a broken profile can't invalidate the whole subscription.
        internal static async Task<Dictionary<string,int>> TrialDelays(string data,VpnNode[] nodes,Action<VpnNode,int> result,CancellationToken cancel,bool google=false,bool head=false)
        {
            var values=new Dictionary<string,int>();
            Action<VpnNode,int> record=(node,delay)=>{
                values[node.Key]=delay;
                if (result!=null) result(node,delay);
            };
            var remaining=new Queue<VpnNode[]>();
            for (int offset=0;offset<nodes.Length;offset+=24) {
                var chunk=nodes.Skip(offset).Take(24).ToArray();
                var allowed=chunk.Where(PublicTrial).ToArray();
                foreach (var invalid in chunk.Except(allowed)) record(invalid,-1);
                if (allowed.Length!=0) remaining.Enqueue(allowed);
            }
            int failures=0;
            while (remaining.Count!=0 && !cancel.IsCancellationRequested) {
                var batch=remaining.Dequeue();
                using (var probe=new VpnCore(data)) {
                    try {
                        await probe.StartTrial(batch,false,cancel).ConfigureAwait(false);
                        int next=0;
                        Func<Task> runner=async ()=>{
                            while (!cancel.IsCancellationRequested) {
                                int i=Interlocked.Increment(ref next)-1;
                                if (i>=batch.Length) break;
                                int ms;
                                try { ms=await VpnHttpProbe.Measure(probe.selector.Ports[0],VpnConfiguration.TrialTag(i),probe.selector.Passwords[0],ProbeUrl(google),head,cancel).ConfigureAwait(false); }
                                catch (OperationCanceledException) { return; }
                                catch { ms=-1; }
                                lock (values) {
                                    if (cancel.IsCancellationRequested) return;
                                    record(batch[i],ms);
                                }
                            }
                        };
                        await Task.WhenAll(Enumerable.Range(0,Math.Min(5,batch.Length)).Select(i=>runner())).ConfigureAwait(false);
                    } catch (OperationCanceledException) { break; }
                    catch (Exception ex) {
                        if (!(ex is InvalidOperationException || ex is InvalidDataException || ex is FormatException)) throw;
                        if (batch.Length>1 && ++failures<=8) {
                            remaining.Enqueue(batch.Take(batch.Length/2).ToArray());
                            remaining.Enqueue(batch.Skip(batch.Length/2).ToArray());
                        } else foreach (var n in batch) record(n,-1);
                    }
                }
            }
            return values;
        }
    }
}
