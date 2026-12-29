using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace ZapretDesktop
{
    // After TUN accepts an application's connection, the new physical socket
    // belongs to the outbound process. Two authenticated, loopback-only relays
    // keep the two kinds of non-VPN traffic distinct for winws2. No relay is
    // needed in VPN-only mode or for the ordinary domain-based path.
    internal sealed class VpnApplicationRelay
    {
        internal const string DirectFile="zapret-direct-"+VpnCore.Version+".exe";
        internal const string StrategyFile="zapret-strategy-"+VpnCore.Version+".exe";
        internal const string DirectTag="app-direct", StrategyTag="app-strategy";
        internal readonly RouteMode Mode;
        internal readonly int Port;
        internal readonly string Password=VpnSelector.Secret();
        internal string FileName { get { return Mode==RouteMode.Zapret ? StrategyFile : DirectFile; } }
        internal string Tag { get { return Mode==RouteMode.Zapret ? StrategyTag : DirectTag; } }
        internal VpnApplicationRelay(RouteMode mode,int port)
        {
            if (mode!=RouteMode.Zapret && mode!=RouteMode.Exclude) throw new ArgumentOutOfRangeException("mode");
            Mode=mode;
            Port=port;
        }
        internal Map Outbound()
        {
            var bridge=VpnImport.Bridge("loopback",Port,Password).Outbound;
            bridge["tag"]=Tag;
            return bridge;
        }
        internal string Configuration(bool localOnly)
        {
            var config=new Map {
                {"log",new { level="info",timestamp=false }},
                {"inbounds",new[]{new {type="socks",listen="127.0.0.1",listen_port=Port,
                    users=new[]{new {username="client",password=Password}}}}},
                {"outbounds",new[]{new {type="direct",tag="exit"}}}
            };
            if (localOnly) {
                config["route"]=new {rules=new object[] {
                    new { ip_cidr=new[]{"127.0.0.1/32"},action="route",outbound="exit" },new {action="reject"}
                }};
            } else {
                config["dns"]=new {servers=new[]{new {type="https",tag="base",server="1.1.1.1"}}};
                config["route"]=new {auto_detect_interface=true,default_domain_resolver="base",final="exit"};
            }
            return VpnProfiles.Json.Serialize(config);
        }
    }

    internal sealed partial class VpnCore
    {
        VpnCore[] applicationRelays=new VpnCore[0];
        string DataRoot { get { return Path.GetDirectoryName(Path.GetDirectoryName(file)); } }
        VpnCore(string data,string relayName)
        {
            if (relayName!=VpnApplicationRelay.DirectFile && relayName!=VpnApplicationRelay.StrategyFile)
                throw new ArgumentException("Некорректное имя компонента маршрутизации.");
            file=Path.Combine(data,"vpn",relayName);
        }
        async Task StartApplicationRelays(VpnSelector control,bool localOnly,CancellationToken token)
        {
            if (control.Relays.Length==0) return;
            var workers=control.Relays.Select(r=>new VpnCore(DataRoot,r.FileName)).ToArray();
            applicationRelays=workers;
            // Each role has a separate verified image. All children are owned by
            // this session's Windows jobs and are torn down on startup failure.
            await Task.WhenAll(workers.Select((worker,index)=>worker.Launch(control.Relays[index].Tag,
                control.Relays[index].Configuration(localOnly),token)));
        }
        internal bool HasProcessRoutes { get { return Running && selector!=null && selector.SplitApplications; } }
        string[] ActiveEnginePaths()
        {
            return new[]{file,helper.file}.Concat(applicationRelays.Select(relay=>relay.file))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
    }
}
