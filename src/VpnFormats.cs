using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace ZapretDesktop
{
    internal static partial class VpnImport
    {
        // Keep the optional downstream transport narrow. It is not a second
        // arbitrary Xray configuration and cannot load files, hooks or dialers.
        static Map XhttpDownload(Map raw)
        {
            string host=Get(raw,"address").Trim('[',']').TrimEnd('.');
            int port;
            string network=Get(raw,"network",Get(raw,"method","xhttp"));
            if ((network!="xhttp" && network!="splithttp") || Uri.CheckHostName(host)==UriHostNameType.Unknown ||
                !Int32.TryParse(Get(raw,"port"),out port) || port<1 || port>65535 || raw.ContainsKey("finalmask")) throw new FormatException();
            System.Net.IPAddress ip;
            if (System.Net.IPAddress.TryParse(host,out ip) ? !ServerLatency.Public(ip) :
                !host.Contains(".") || host.EndsWith(".localhost",StringComparison.OrdinalIgnoreCase) || host.EndsWith(".local",StringComparison.OrdinalIgnoreCase))
                throw new FormatException();
            string security=Get(raw,"security","none").ToLowerInvariant();
            if (security!="none" && security!="tls" && security!="reality") throw new FormatException();
            var stream=new Map { {"network","xhttp"},{"address",host},{"port",port},{"security",security} };
            if (raw.ContainsKey("sockopt") && Get((Map)raw["sockopt"],"dialerProxy")!="") throw new FormatException();
            if (ip==null) stream["sockopt"]=new Map { {"domainStrategy","ForceIP"} };
            if (security!="none") {
                string section=security+"Settings";
                var tls=raw.ContainsKey(section) ? (Map)raw[section] : new Map();
                if (Yes(tls,"allowInsecure") || Yes(tls,"insecure") || tls.ContainsKey("certificates") ||
                    tls.ContainsKey("masterKeyLog") || tls.ContainsKey("echSockopt") || Yes(tls,"disableSystemRoot")) throw new FormatException();
                var clean=Pick(tls,security=="tls" ? "serverName fingerprint alpn minVersion maxVersion pinnedPeerCertSha256 verifyPeerCertByName" :
                    "serverName fingerprint publicKey password shortId spiderX mldsa65Verify");
                if (security=="reality" && Get(clean,"publicKey",Get(clean,"password"))=="") throw new FormatException();
                stream[section]=clean;
            }
            string sectionName=raw.ContainsKey("xhttpSettings") ? "xhttpSettings" : "splithttpSettings";
            var http=raw.ContainsKey(sectionName) ? (Map)raw[sectionName] : new Map();
            var options=XhttpExtra(http,false);
            foreach (var kv in Pick(http,"host path mode")) options[kv.Key]=kv.Value;
            stream["xhttpSettings"]=options;
            return stream;
        }

        static Map XhttpExtra(Map opts,bool allowDownload=true)
        {
            string mode=Get(opts,"mode");
            if (opts.ContainsKey("extra") && opts["extra"]!=null) opts=(Map)opts["extra"];
            var extra=Pick(opts,"xPaddingBytes xPaddingObfsMode xPaddingKey xPaddingHeader xPaddingPlacement xPaddingMethod noGRPCHeader noSSEHeader scMaxEachPostBytes scMinPostsIntervalMs scMaxBufferedPosts scStreamUpServerSecs uplinkHTTPMethod sessionPlacement sessionKey seqPlacement seqKey uplinkDataPlacement uplinkDataKey");
            if (opts.ContainsKey("downloadSettings") && opts["downloadSettings"]!=null) {
                if (!allowDownload || mode=="stream-one") throw new FormatException();
                extra["downloadSettings"]=XhttpDownload((Map)opts["downloadSettings"]);
            }
            if (opts.ContainsKey("xmux") && opts["xmux"]!=null) extra["xmux"]=Pick((Map)opts["xmux"],"maxConcurrency maxConnections cMaxReuseTimes hMaxRequestTimes hMaxReusableSecs hKeepAlivePeriod");
            if (opts.ContainsKey("headers")) {
                var h=(Map)opts["headers"];
                if (h.Keys.Any(k=>!Regex.IsMatch(k,@"^[A-Za-z0-9-]{1,80}$") || !(h[k] is string) || Get(h,k).Any(Char.IsControl))) throw new FormatException();
                extra["headers"]=h;
            }
            return extra;
        }
        internal static VpnNode Bridge(string name,int port,string secret)
        {
            return new VpnNode { Name=name,Outbound=new Map {
                {"type","socks"},{"server","127.0.0.1"},{"server_port",port},{"version","5"},{"username","client"},{"password",secret}
            }};
        }
        internal static string XrayConfig(VpnNode node,int port,string secret)
        {
            var n=Sanitize(node.Outbound);
            var transport=n.ContainsKey("transport") ? (Map)n["transport"] : new Map();
            string network=Get(transport,"type","tcp");
            var stream=new Map { {"network",network} };
            if (network=="xhttp") {
                var opts=transport.ContainsKey("extra") ? (Map)transport["extra"] : new Map();
                opts["host"]=Get(transport,"host"); opts["path"]=Get(transport,"path","/"); opts["mode"]=Get(transport,"mode","auto");
                stream["xhttpSettings"]=opts;
            } else if (network=="ws" || network=="httpupgrade") {
                var opts=new Map { {"path",Get(transport,"path","/")} };
                if (Get(transport,"host")!="") opts["host"]=Get(transport,"host");
                if (transport.ContainsKey("headers")) opts["headers"]=transport["headers"];
                if (network=="ws" && transport.ContainsKey("max_early_data"))
                    opts["path"]=opts["path"]+(((string)opts["path"]).Contains("?") ? "&ed="+transport["max_early_data"] : "?ed="+transport["max_early_data"]);
                stream[network+"Settings"]=opts;
            } else if (network=="grpc") stream["grpcSettings"]=new {serviceName=Get(transport,"service_name")};
            else if (network!="tcp") throw new InvalidDataException("Для этого транспорта нужен другой профиль Xray.");
            if (n.ContainsKey("tls") && Get((Map)n["tls"],"enabled")=="True") {
                var tls=(Map)n["tls"];
                var settings=new Map { {"serverName",Get(tls,"server_name")} };
                if (tls.ContainsKey("utls")) settings["fingerprint"]=Get((Map)tls["utls"],"fingerprint","chrome");
                if (tls.ContainsKey("certificate") || tls.ContainsKey("certificate_public_key_sha256")) throw new InvalidDataException("Для этого профиля Xray нужен отдельный сертификат.");
                if (tls.ContainsKey("reality")) {
                    var r=(Map)tls["reality"];
                    settings["publicKey"]=Get(r,"public_key"); settings["shortId"]=Get(r,"short_id");
                    stream["security"]="reality"; stream["realitySettings"]=settings;
                } else {
                    if (tls.ContainsKey("alpn")) settings["alpn"]=tls["alpn"];
                    stream["security"]="tls"; stream["tlsSettings"]=settings;
                }
            }
            // A new server's own DNS must never depend on the tunnel being switched.
            if (Uri.CheckHostName(Get(n,"server"))==UriHostNameType.Dns)
                stream["sockopt"]=new { domainStrategy="ForceIP" };
            var server=new Map { {"address",n["server"]},{"port",n["server_port"]} };
            var protocol=Get(n,"type");
            bool trojan=protocol=="trojan";
            if (trojan) server["password"]=n["password"];
            else {
                var user=new Map { {"id",n["uuid"]} };
                if (protocol=="vless") { user["encryption"]=Get(n,"encryption","none"); user["flow"]=Get(n,"flow"); }
                else user["security"]=Get(n,"security","auto");
                server["users"]=new[]{user};
            }
            return VpnProfiles.Json.Serialize(new {
                log=new { loglevel="warning" },
                dns=new {servers=new[]{"https+local://1.1.1.1/dns-query"}},
                inbounds=new[]{new { listen="127.0.0.1",port=port,protocol="socks",
                    settings=new { auth="password",accounts=new[]{new { user="client",pass=secret }},udp=true,ip="127.0.0.1" } }},
                outbounds=new[]{new { protocol=protocol,settings=new Map { {trojan ? "servers" : "vnext",new[]{server}} },streamSettings=stream }}
            });
        }

        static bool IsClash(string text) { return Regex.IsMatch(text,@"(?m)^[ \t]*proxies\s*:"); }
        static readonly Lazy<Assembly> Yaml=new Lazy<Assembly>(()=>{
            using (var stream=typeof(VpnImport).Assembly.GetManifestResourceStream("Vpn.YamlDotNet.dll"))
            using (var bytes=new MemoryStream()) { stream.CopyTo(bytes); return Assembly.Load(bytes.ToArray()); }
        });

        // Parse events only. Aliases, type construction and external providers are never expanded.
        static object YamlValue(dynamic parser,int depth,ref int budget)
        {
            if (depth>18 || --budget<0) throw new FormatException();
            string kind=parser.Current.GetType().Name;
            if (kind=="Scalar") { string value=parser.Current.Value; parser.MoveNext(); return value; }
            if (kind=="MappingStart") {
                var map=new Map(); parser.MoveNext();
                while (parser.Current.GetType().Name!="MappingEnd") {
                    string key=(string)YamlValue(parser,depth+1,ref budget);
                    map.Add(key,YamlValue(parser,depth+1,ref budget));
                }
                parser.MoveNext(); return map;
            }
            if (kind=="SequenceStart") {
                var items=new List<object>(); parser.MoveNext();
                while (parser.Current.GetType().Name!="SequenceEnd") items.Add(YamlValue(parser,depth+1,ref budget));
                parser.MoveNext(); return items.ToArray();
            }
            throw new FormatException();
        }
        static void ReadClash(string text,VpnSubscription sub)
        {
            dynamic parser=Activator.CreateInstance(Yaml.Value.GetType("YamlDotNet.Core.Parser"),new StringReader(text));
            parser.MoveNext(); parser.MoveNext(); parser.MoveNext();
            int budget=90000;
            var root=(Map)YamlValue(parser,0,ref budget);
            foreach (var item in (object[])root["proxies"]) {
                try { Add(sub,ClashNode((Map)item)); } catch { sub.Skipped++; }
            }
        }
        static bool Yes(Map raw,string key) { return new[]{"1","true","yes","on"}.Contains(Get(raw,key).Trim(),StringComparer.OrdinalIgnoreCase); }
        static Map ClashNode(Map raw)
        {
            string type=Get(raw,"type"),network=Get(raw,"network","tcp");
            if (type=="ss") type="shadowsocks";
            if (type=="socks5") type="socks";
            if (type=="hy2") type="hysteria2";
            if (!Types.Contains(type) || Yes(raw,"skip-cert-verify") || Yes(raw,"insecure") || (type!="shadowsocks" && Get(raw,"plugin")!="") || raw.ContainsKey("dialer-proxy")) throw new FormatException();
            if (type=="wireguard") return WireGuardClash(raw);
            var n=Pick(raw,"server uuid username password flow country");
            n["type"]=type; n["server_port"]=Get(raw,"port"); n["tag"]=Get(raw,"name");
            if (type=="shadowsocks") {
                n["method"]=Get(raw,"cipher");
                if (Get(raw,"plugin")!="") ClashBuiltinTransport(n,raw);
            }
            if (type=="vmess") { n["security"]=Get(raw,"cipher","auto"); n["alter_id"]=Int32.Parse(Get(raw,"alterId","0")); }
            if (type=="hysteria" || type=="hysteria2") {
                if (Get(raw,"ports")!="") raw["mport"]=raw["ports"];
                if (type=="hysteria" && raw.ContainsKey("auth")) { n["auth"]=raw["auth"]; raw.Remove("auth"); }
                HysteriaOptions(n,raw);
            }
            if (type=="tuic") {
                if (Get(raw,"congestion-controller")!="") n["congestion_control"]=Get(raw,"congestion-controller");
                if (Get(raw,"udp-relay-mode")!="") n["udp_relay_mode"]=Get(raw,"udp-relay-mode");
            }
            if (type=="vless" && Get(raw,"encryption")!="") n["encryption"]=Get(raw,"encryption");
            if (Yes(raw,"tls") || raw.ContainsKey("reality-opts") || new[]{"hysteria","hysteria2","tuic","anytls","trojan"}.Contains(type)) {
                var tls=new Map { {"enabled",true},{"server_name",Get(raw,"servername",Get(raw,"sni"))} };
                if (raw.ContainsKey("alpn")) tls["alpn"]=raw["alpn"];
                if (raw.ContainsKey("client-fingerprint") || raw.ContainsKey("reality-opts"))
                    tls["utls"]=new Map { {"enabled",true},{"fingerprint",Get(raw,"client-fingerprint","chrome")} };
                if (raw.ContainsKey("reality-opts")) {
                    var opts=(Map)raw["reality-opts"];
                    tls["reality"]=new Map { {"enabled",true},{"public_key",Get(opts,"public-key")},{"short_id",Get(opts,"short-id")} };
                }
                n["tls"]=tls;
            }
            if (network!="tcp" && network!="raw") {
                var opts=raw.ContainsKey(network+"-opts") ? (Map)raw[network+"-opts"] : new Map();
                var t=new Map { {"type",network=="h2" ? "http" : network} };
                if (network=="grpc") t["service_name"]=Get(opts,"grpc-service-name");
                else {
                    t["path"]=opts.ContainsKey("path") && !(opts["path"] is string) ? Items(opts["path"]).First() : Get(opts,"path","/");
                    if (opts.ContainsKey("headers")) t["headers"]=opts["headers"];
                    if (network=="ws") {
                        if (Get(opts,"early-data-header-name")!="") t["early_data_header_name"]=Get(opts,"early-data-header-name");
                        EarlyData(t,Get(opts,"max-early-data"));
                        if (Yes(opts,"v2ray-http-upgrade")) {
                            t["type"]="httpupgrade";
                            if (opts.ContainsKey("headers")) { t["host"]=Get((Map)opts["headers"],"Host"); t.Remove("headers"); }
                            t.Remove("max_early_data"); t.Remove("early_data_header_name");
                        }
                    }
                    if ((network=="h2" || network=="http" || network=="httpupgrade") && opts.ContainsKey("host")) t["host"]=opts["host"];
                    if (network=="xhttp") {
                        t["host"]=Get(opts,"host"); t["mode"]=Get(opts,"mode","auto");
                        if (opts.ContainsKey("extra")) t["extra"]=XhttpExtra((Map)opts["extra"]);
                    }
                }
                n["transport"]=t;
            }
            return n;
        }
    }
}
