using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace ZapretDesktop
{
    internal sealed class VpnNode
    {
        public string Name { get; set; }
        public string Key { get; set; }
        public string CountryCode { get; set; }
        public Map Outbound { get; set; }
        internal bool SameSettings(Map value) { return Outbound==value || VpnProfiles.Json.Serialize(Outbound)==VpnProfiles.Json.Serialize(value); }
        internal bool Xhttp { get { object value; return Outbound.TryGetValue("transport",out value) && ((Map)value)["type"].ToString()=="xhttp"; } }
        internal bool NeedsXray { get { return Xhttp || Outbound.ContainsKey("encryption"); } }
        internal bool Datagram { get { return new[]{"tuic","hysteria2","hysteria","wireguard"}.Contains((string)Outbound["type"]); } }
        internal string Protocol
        {
            get {
                var type=Outbound["type"].ToString();
                if (type=="wireguard") return "WireGuard";
                if (type=="shadowsocks") return "Shadowsocks";
                if (type=="hysteria2") return "Hysteria 2";
                if (type=="anytls") return "AnyTLS";
                if (type=="trojan") type="Trojan";
                else if (type=="vmess") type="VMess";
                else if (type=="http" && Outbound.ContainsKey("tls") && ((Map)Outbound["tls"]).ContainsKey("enabled") && true.Equals(((Map)Outbound["tls"])["enabled"])) type="HTTPS";
                else type=type.ToUpperInvariant();
                return type+(Xhttp ? " · XHTTP" : "");
            }
        }
    }

    internal sealed partial class VpnSubscription
    {
        public string Name { get; set; }
        public string Url { get; set; }
        public string Updated { get; set; }
        public string Usage { get; set; }
        public int RefreshHours { get; set; }
        public string Announcement { get; set; }
        public int Skipped { get; set; }
        public List<VpnNode> Nodes { get; set; }
    }

    internal sealed partial class VpnProfiles
    {
        public List<VpnSubscription> Sources { get; set; }
        public string Selected { get; set; }
        public bool AllTraffic { get; set; }
        public bool KillSwitch { get; set; }
        public VpnProfiles() { Sources=new List<VpnSubscription>(); Favorites=new List<string>(); }
        internal VpnNode Current { get { var source=SourceOf(Selected); return source==null ? null : source.Index[Selected]; } }
        internal static JavaScriptSerializer Json { get { return new JavaScriptSerializer { MaxJsonLength=8388608, RecursionLimit=24 }; } }
        internal static VpnProfiles Load(string folder)
        {
            string path=Path.Combine(folder,"vpn.dat");
            if (!File.Exists(path)) return new VpnProfiles();
            try {
                byte[] plain=ProtectedData.Unprotect(File.ReadAllBytes(path),null,DataProtectionScope.CurrentUser);
                try {
                    var value=Json.Deserialize<VpnProfiles>(Encoding.UTF8.GetString(plain));
                    value.Validate();
                    return value;
                }
                finally { Array.Clear(plain,0,plain.Length); }
            } catch { throw new InvalidDataException("Не удалось открыть VPN-профиль. Войди в ту учётную запись Windows, где добавлял подписки."); }
        }
        internal void Save(string folder)
        {
            Directory.CreateDirectory(folder);
            string path=Path.Combine(folder,"vpn.dat"), temp=path+"."+Guid.NewGuid().ToString("N");
            byte[] plain=Encoding.UTF8.GetBytes(Json.Serialize(this));
            try {
                File.WriteAllBytes(temp,ProtectedData.Protect(plain,null,DataProtectionScope.CurrentUser));
                if (File.Exists(path)) File.Replace(temp,path,null); else File.Move(temp,path);
            } finally { Array.Clear(plain,0,plain.Length); if (File.Exists(temp)) File.Delete(temp); }
        }
        internal void Replace(VpnSubscription previous,VpnSubscription next)
        {
            int index=previous==null ? -1 : Sources.IndexOf(previous);
            if (previous!=null && index<0) throw new InvalidOperationException("Список подписок изменился. Повтори действие.");
            if (next!=null && Sources.Any(s=>s!=previous && s.Nodes.Any(n=>next.Index.ContainsKey(n.Key))))
                throw new InvalidDataException("Сервер уже добавлен. Укажи другое название для списка.");
            if (previous!=null) {
                var match=SelectionMap(next);
                if (previous.Index.ContainsKey(Selected ?? "")) Selected=match(previous.Index[Selected]);
                Favorites=Favorites.Select(k=>previous.Index.ContainsKey(k) ? match(previous.Index[k]) : k)
                    .Where(k=>k!=null).Distinct().ToList();
                if (next==null) Sources.RemoveAt(index); else Sources[index]=next;
            } else if (next!=null) Sources.Add(next);
            if (Current==null) Selected=null;
        }
    }

    internal static partial class VpnImport
    {
        const int Limit=2097152;
        static readonly string[] Types={"vless","vmess","shadowsocks","trojan","hysteria","hysteria2","tuic","anytls","socks","http","wireguard"};
        static string Get(Map obj,string key,string fallback="")
        {
            object v;
            return obj.TryGetValue(key,out v) && v!=null ? v.ToString() : fallback;
        }
        static string Decode(string text)
        {
            text=new string(text.Where(c=>!Char.IsWhiteSpace(c)).ToArray()).Replace('-','+').Replace('_','/');
            return new UTF8Encoding(false,true).GetString(Convert.FromBase64String(text.PadRight((text.Length+3)/4*4,'=')));
        }
        static string Clean(string name)
        {
            return new string(name.Where(c=>!Char.IsControl(c) && Char.GetUnicodeCategory(c)!=System.Globalization.UnicodeCategory.Format).Take(90).ToArray()).Trim();
        }
        static string Field(string value)
        {
            if (value.StartsWith("base64:",StringComparison.OrdinalIgnoreCase)) {
                try { return Clean(Decode(value.Substring(7))); } catch { return ""; }
            }
            return Clean(value);
        }
        internal static VpnSubscription Parse(string text,string name,string url)
        {
            var sub=new VpnSubscription { Url=url,Name=Clean(name ?? ""),Updated=DateTime.Now.ToString("dd.MM.yyyy HH:mm"),UpdatedUtc=VpnTime.Now,Nodes=new List<VpnNode>() };
            try {
                if (text.Length>Limit) throw new FormatException();
                text=ReadMetadata(text,sub);
                if (!IsClash(text) && !text.Contains("://") && !text.StartsWith("{") && !text.StartsWith("[")) text=ReadMetadata(Decode(text),sub);
                if (!String.IsNullOrWhiteSpace(name)) sub.Name=Clean(name);
                if (sub.Name=="") sub.Name="Мои серверы";
                if (IsClash(text)) ReadClash(text,sub);
                else if (text.StartsWith("[Interface]",StringComparison.OrdinalIgnoreCase)) Add(sub,WireGuardFile(text));
                else if (text.StartsWith("{") || text.StartsWith("[")) {
                    var value=VpnProfiles.Json.DeserializeObject(text);
                    foreach (var item in value as object[] ?? new[]{value}) {
                        try { ReadJsonEntry(item,sub); } catch { sub.Skipped++; }
                    }
                } else foreach (string line in text.Split('\n').Select(l=>l.Trim()).Where(l=>l!="" && !l.StartsWith("#"))) {
                    if (line.Length>32768 || !line.Contains("://")) { sub.Skipped++; continue; }
                    try { Add(sub,Link(line)); } catch { sub.Skipped++; }
                }
            } catch { throw new InvalidDataException("Не удалось разобрать подписку. Проверь формат ссылки, списка, JSON, YAML или профиля WireGuard."); }
            if (sub.Nodes.Count==0) throw new InvalidDataException("Нет поддерживаемых серверов. Проверь формат подписки или вставь ссылку сервера.");
            return sub;
        }

        static void Add(VpnSubscription sub,Map raw)
        {
            if (sub.Nodes.Count>=1000) throw new FormatException();
            var node=Sanitize(raw);
            string name=Clean(Get(raw,"tag"));
            if (name=="") name=node["server"].ToString();
            string identity=String.Join("\n",sub.Url??sub.Name,name,node["type"],node["server"],node["server_port"]);
            if (node.ContainsKey("transport") && Get((Map)node["transport"],"type")=="xhttp") identity+="\nxhttp";
            string key=StableKey(identity);
            if (sub.Index.ContainsKey(key)) {
                if (sub.Index[key].SameSettings(node)) throw new FormatException();
                key=StableKey(identity+"\n"+VpnProfiles.Json.Serialize(node));
                if (sub.Index.ContainsKey(key)) throw new FormatException();
            }
            string country=Get(raw,"country",Get(raw,"country_code")).ToUpperInvariant();
            var added=new VpnNode { Name=name,Key=key,Outbound=node,CountryCode=System.Text.RegularExpressions.Regex.IsMatch(country,"^[A-Z]{2}$") ? country : null };
            sub.Nodes.Add(added); sub.Index.Add(added.Key,added);
        }

        // Import only connection fields. Never run a provider's inbounds, scripts,
        // DNS, certificate paths, routing, management API, or logging configuration.
        static Map Pick(Map source,string keys)
        {
            var output=new Map();
            foreach (string key in keys.Split(' ')) if (source.ContainsKey(key)) {
                object v=source[key];
                if (v is string || v is bool || v is int || v is long)
                    output[key]=v;
                else if (v is System.Collections.IList && ((System.Collections.IList)v).Cast<object>().All(x=>x is string))
                    output[key]=((System.Collections.IList)v).Cast<string>().ToArray();
                else throw new FormatException();
            }
            return output;
        }
        internal static Map Sanitize(Map raw)
        {
            string type=Get(raw,"type"), host=Get(raw,"server").Trim('[',']');
            if (type=="wireguard") return SafeWireGuard(WireGuardProfile(raw));
            int port;
            if (!Types.Contains(type) || Uri.CheckHostName(host)==UriHostNameType.Unknown || !Int32.TryParse(Get(raw,"server_port"),out port) || port<1 || port>65535)
                throw new FormatException();
            if (Get(raw,"plugin")!="" && type!="shadowsocks" || Get(raw,"detour")!="") throw new FormatException();
            var result=Pick(raw,"type server uuid password username method flow security alter_id packet_encoding network version congestion_control udp_relay_mode zero_rtt_handshake up_mbps down_mbps global_padding authenticated_length");
            result["server"]=host; result["server_port"]=port; result["tag"]="vpn";
            if (type=="shadowsocks") {
                if (Get(raw,"method")=="") throw new FormatException();
                if (Get(raw,"plugin")!="") SetBuiltinTransport(result,Get(raw,"plugin"),Get(raw,"plugin_opts"));
            }
            if (type=="hysteria" || type=="hysteria2") {
                if (type=="hysteria") {
                    foreach (string key in new[]{"auth","auth_str","up","down"}) if (raw.ContainsKey(key)) result[key]=Get(raw,key);
                    if (Get(raw,"obfs")!="") result["obfs"]=Get(raw,"obfs");
                }
                if (raw.ContainsKey("server_ports")) {
                    result["server_ports"]=PortRanges(String.Join(",",Items(raw["server_ports"])));
                    if (raw.ContainsKey("hop_interval")) result["hop_interval"]=Get(raw,"hop_interval");
                }
            }
            if (new[]{"vless","vmess","tuic"}.Contains(type)) {
                Guid uuid; if (!Guid.TryParse(Get(raw,"uuid"),out uuid)) throw new FormatException();
            }
            if (new[]{"shadowsocks","trojan","hysteria2","tuic","anytls"}.Contains(type) && Get(raw,"password")=="") throw new FormatException();
            if (raw.ContainsKey("tls")) {
                var tls=(Map)raw["tls"];
                if (Yes(tls,"insecure") || Yes(tls,"allowInsecure") || Yes(tls,"skip-cert-verify") || tls.ContainsKey("certificate_path") ||
                    tls.ContainsKey("client_key_path") || tls.ContainsKey("client_certificate_path") || tls.ContainsKey("certificate_public_key_sha256_path")) throw new FormatException();
                var safe=Pick(tls,"enabled server_name disable_sni alpn min_version max_version cipher_suites certificate certificate_public_key_sha256");
                if (tls.ContainsKey("utls")) safe["utls"]=Pick((Map)tls["utls"],"enabled fingerprint");
                if (tls.ContainsKey("reality")) safe["reality"]=Pick((Map)tls["reality"],"enabled public_key short_id");
                result["tls"]=safe;
            }
            if (raw.ContainsKey("transport")) {
                var t=(Map)raw["transport"];
                if (!new[]{"xhttp","ws","http","httpupgrade","grpc","quic"}.Contains(Get(t,"type"))) throw new FormatException();
                var safe=Pick(t,"type host mode path method service_name max_early_data early_data_header_name");
                if (Get(t,"type")=="xhttp") {
                    if (!new[]{"vless","vmess","trojan"}.Contains(type)) throw new FormatException();
                    if (t.ContainsKey("extra")) {
                        var extra=XhttpExtra((Map)t["extra"]);
                        if (Get(t,"mode")=="stream-one" && extra.ContainsKey("downloadSettings")) throw new FormatException();
                        safe["extra"]=extra;
                    }
                }
                if (t.ContainsKey("headers")) safe["headers"]=Pick((Map)t["headers"],"Host host User-Agent Origin Referer");
                result["transport"]=safe;
            }
            if (Get(raw,"encryption")!="" && Get(raw,"encryption")!="none") {
                if (type!="vless" || Get(raw,"encryption").Length>2048 ||
                    result.ContainsKey("transport") && !new[]{"xhttp","ws","httpupgrade","grpc"}.Contains(Get((Map)result["transport"],"type"))) throw new FormatException();
                result["encryption"]=Get(raw,"encryption");
            }
            if (type=="hysteria2" && raw.ContainsKey("obfs")) result["obfs"]=Pick((Map)raw["obfs"],"type password");
            if (raw.ContainsKey("multiplex")) result["multiplex"]=Pick((Map)raw["multiplex"],"enabled protocol max_connections min_streams max_streams padding");
            return result;
        }

        static Map FromXray(Map raw,string title,Map server,Map user)
        {
            string type=Get(raw,"protocol");
            bool uuid=type=="vless" || type=="vmess";
            if (!uuid && type!="trojan" && type!="shadowsocks" && type!="http" && type!="socks") throw new FormatException();
            var node=new Map { {"type",type},{"tag",title=="" ? Get(raw,"tag") : title},
                {"server",Get(server,"address")},{"server_port",server["port"]} };
            if (uuid) {
                node["uuid"]=Get(user,"id");
                if (type=="vless") {
                    if (Get(user,"encryption","none")!="none") node["encryption"]=Get(user,"encryption");
                    if (Get(user,"flow")!="") node["flow"]=Get(user,"flow");
                } else {
                    node["security"]=Get(user,"security","auto");
                    node["alter_id"]=Int32.Parse(Get(user,"alterId","0"));
                }
            } else if (type=="socks" || type=="http") {
                if (type=="socks") node["version"]="5";
                if (Get(user,"user")!="") { node["username"]=Get(user,"user"); node["password"]=Get(user,"pass"); }
            } else {
                node["password"]=Get(server,"password");
                if (type=="shadowsocks") {
                    if (Get(server,"plugin")!="") throw new FormatException();
                    node["method"]=Get(server,"method");
                }
            }
            if (!raw.ContainsKey("streamSettings")) return node;
            var stream=(Map)raw["streamSettings"];
            if (stream.ContainsKey("sockopt") && Get((Map)stream["sockopt"],"dialerProxy")!="") throw new FormatException();
            string security=Get(stream,"security","none"),network=Get(stream,"network","tcp");
            if (security=="tls" || security=="reality") {
                var opts=stream.ContainsKey(security+"Settings") ? (Map)stream[security+"Settings"] : new Map();
                if (Yes(opts,"allowInsecure") || Yes(opts,"insecure") || opts.ContainsKey("certificates")) throw new FormatException();
                var tls=new Map { {"enabled",true},{"server_name",Get(opts,"serverName")} };
                if (opts.ContainsKey("alpn")) tls["alpn"]=opts["alpn"];
                if (security=="reality" || Get(opts,"fingerprint")!="")
                    tls["utls"]=new Map { {"enabled",true},{"fingerprint",Get(opts,"fingerprint","chrome")} };
                if (security=="reality") tls["reality"]=new Map { {"enabled",true},
                    {"public_key",Get(opts,"publicKey",Get(opts,"password"))},{"short_id",Get(opts,"shortId")} };
                node["tls"]=tls;
            } else if (security!="none") throw new FormatException();
            if (network=="xhttp" || network=="splithttp") {
                string key=stream.ContainsKey("xhttpSettings") ? "xhttpSettings" : "splithttpSettings";
                var opts=stream.ContainsKey(key) ? (Map)stream[key] : new Map();
                var transport=Pick(opts,"host path mode");
                transport["type"]="xhttp"; transport["extra"]=XhttpExtra(opts);
                node["transport"]=transport;
            }
            else if (network=="ws" || network=="grpc" || network=="httpupgrade") {
                var options=stream.ContainsKey(network+"Settings") ? (Map)stream[network+"Settings"] : new Map();
                var transport=new Map { {"type",network} };
                if (network=="grpc") transport["service_name"]=Get(options,"serviceName");
                else {
                    transport["path"]=Get(options,"path","/");
                    if (network=="httpupgrade") transport["host"]=Get(options,"host");
                    else if (Get(options,"host")!="") transport["headers"]=new Map { {"Host",Get(options,"host")} };
                    else if (options.ContainsKey("headers")) transport["headers"]=options["headers"];
                    if (network=="ws") EarlyData(transport,Get(options,"maxEarlyData"));
                }
                node["transport"]=transport;
            } else if (network=="h2" || network=="http") {
                var h=(Map)stream["httpSettings"];
                var t=Pick(h,"path host method headers"); t["type"]="http"; node["transport"]=t;
            } else if (network!="tcp" && network!="raw") throw new FormatException();
            return node;
        }

        static Map Link(string line)
        {
            string[] fragment=line.Split(new[]{'#'},2);
            string tag=fragment.Length==2 ? Uri.UnescapeDataString(fragment[1]) : "";
            string[] parts=fragment[0].Split(new[]{'?'},2);
            string address=parts[0], type=address.Substring(0,address.IndexOf(':')).ToLowerInvariant();
            if (type=="hy2") type="hysteria2";
            string scheme=type;
            if (type=="socks5" || type=="socks5h" || type=="socks4" || type=="socks4a") type="socks";
            if (type=="https") type="http";
            var q=new Map(StringComparer.OrdinalIgnoreCase);
            if (parts.Length==2) foreach (string field in parts[1].Split('&')) {
                string[] kv=field.Split(new[]{'='},2);
                if (kv.Length==2) q[kv[0]]=Uri.UnescapeDataString(kv[1]);
            }
            if (type=="wireguard" || type=="wg") return WireGuardLink(address,tag,q);
            if (type=="hysteria" || type=="hysteria2") HoppingAddress(ref address,q);
            var node=new Map { {"tag",tag} };
            if (q.ContainsKey("country")) node["country"]=q["country"];
            string network=Get(q,"type","tcp"),security=Get(q,"security","none");
            if (type=="vmess" && !address.Contains("@")) {
                q=VpnProfiles.Json.Deserialize<Map>(Decode(address.Substring(8)));
                node["server"]=Get(q,"add").Trim('[',']'); node["server_port"]=Get(q,"port"); node["uuid"]=Get(q,"id");
                node["security"]=Get(q,"scy","auto"); node["tag"]=Get(q,"ps"); node["alter_id"]=Int32.Parse(Get(q,"aid","0"));
                network=Get(q,"net","tcp"); security=Get(q,"tls");
                if (network=="grpc") q["serviceName"]=Get(q,"path");
            } else {
                if (type=="ss") {
                    type="shadowsocks";
                    if (!address.Contains("@")) {
                        string decoded=Decode(address.Substring(5)); int at=decoded.LastIndexOf('@');
                        address="ss://"+Uri.EscapeDataString(decoded.Substring(0,at))+decoded.Substring(at);
                    }
                }
                var uri=new Uri(address);
                string user=Uri.UnescapeDataString(uri.UserInfo);
                node["server"]=uri.DnsSafeHost;
                node["server_port"]=uri.Port==-1 && (type=="hysteria2" || type=="hysteria" || type=="tuic") ? 443 : uri.Port;
                if (type=="http" || type=="socks") {
                    if (scheme=="https") {
                        if (user=="" || (uri.AbsolutePath!="" && uri.AbsolutePath!="/")) throw new FormatException();
                        security="tls";
                    }
                    if (type=="socks") node["version"]=scheme=="socks4a" ? "4a" : scheme=="socks4" ? "4" : "5";
                    if (user!="") {
                        if (!user.Contains(":") && type=="socks" && (string)node["version"]=="5") user=Decode(user);
                        var auth=user.Split(new[]{':'},2);
                        node["username"]=auth[0]; if (auth.Length>1) node["password"]=auth[1];
                    }
                } else if (type=="vmess") {
                    var auth=user.Split(new[]{':'},2);
                    node["uuid"]=auth.Last();
                    node["security"]=auth.Length==2 ? auth[0] : Get(q,"encryption","auto");
                    node["alter_id"]=Int32.Parse(Get(q,"alterId","0"));
                } else if (type=="vless") {
                    if (Get(q,"encryption","none")!="none") node["encryption"]=Get(q,"encryption");
                    node["uuid"]=user;
                    if (Get(q,"flow")!="") node["flow"]=Get(q,"flow");
                } else if (type=="shadowsocks" || type=="tuic") {
                    if (!user.Contains(":")) user=Decode(user);
                    var pair=user.Split(new[]{':'},2);
                    node[type=="tuic" ? "uuid" : "method"]=pair[0]; node["password"]=pair[1];
                    if (type=="tuic") {
                        node["congestion_control"]=Get(q,"congestion_control","cubic");
                        if (Get(q,"udp_relay_mode")!="") node["udp_relay_mode"]=Get(q,"udp_relay_mode");
                    }
                } else if (type=="hysteria") { if (user!="") node["auth_str"]=user; }
                else if (new[]{"trojan","anytls","hysteria2"}.Contains(type)) node["password"]=user;
                else throw new FormatException();
            }
            node["type"]=type;
            if (Get(q,"plugin")!="") {
                if (type!="shadowsocks") throw new FormatException();
                var transportOptions=Get(q,"plugin").Split(new[]{';'},2);
                SetBuiltinTransport(node,transportOptions[0],transportOptions.Length==2 ? transportOptions[1] : "");
            }
            if (Yes(q,"insecure") || Yes(q,"allowInsecure") || Yes(q,"skip-cert-verify") || Yes(q,"allow_insecure")) throw new FormatException();
            if (type=="hysteria" || type=="hysteria2") HysteriaOptions(node,q);
            if (security=="tls" || security=="reality" || new[]{"trojan","hysteria","hysteria2","tuic","anytls"}.Contains(type)) {
                var tls=new Map { {"enabled",true} };
                string sni=Get(q,"sni"); if (sni=="") sni=Get(q,"peer",Get(q,"host"));
                if (sni!="") tls["server_name"]=sni;
                if (Get(q,"alpn")!="") tls["alpn"]=Get(q,"alpn").Split(',');
                if (security=="reality" || Get(q,"fp")!="") tls["utls"]=new Map { {"enabled",true},{"fingerprint",Get(q,"fp","chrome")} };
                if (security=="reality") {
                    if (Get(q,"pbk")=="") throw new FormatException();
                    tls["reality"]=new Map { {"enabled",true},{"public_key",Get(q,"pbk")},{"short_id",Get(q,"sid")} };
                }
                node["tls"]=tls;
            } else if (security!="" && security!="none") throw new FormatException();
            if (network=="h2") network="http";
            if (network=="splithttp") network="xhttp";
            if (network!="tcp" && network!="raw" && network!="none" && network!="") {
                var transport=new Map { {"type",network} };
                if (network=="grpc") transport["service_name"]=Get(q,"serviceName",Get(q,"path")).TrimStart('/');
                if (network=="xhttp") {
                    transport["path"]=Get(q,"path","/"); transport["host"]=Get(q,"host"); transport["mode"]=Get(q,"mode","auto");
                    if (Get(q,"extra")!="") transport["extra"]=XhttpExtra(VpnProfiles.Json.Deserialize<Map>(Get(q,"extra")));
                }
                if (network=="ws" || network=="httpupgrade" || network=="http") {
                    transport["path"]=Get(q,"path","/");
                    if (network=="ws") EarlyData(transport,Get(q,"ed"));
                    if (Get(q,"host")!="") {
                        if (network=="ws") transport["headers"]=new Map { {"Host",Get(q,"host")} };
                        else transport["host"]=Get(q,"host");
                    }
                }
                node["transport"]=transport;
            }
            return node;
        }
    }
}
