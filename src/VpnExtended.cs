using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace ZapretDesktop
{
    internal static partial class VpnImport
    {
        static void ReadJsonEntry(object item,VpnSubscription sub)
        {
            if (item is string) { Add(sub,Link(((string)item).Trim())); return; }
            var root=(Map)item;
            if (root.ContainsKey("proxies")) {
                foreach (var proxy in (object[])root["proxies"]) {
                    try { Add(sub,ClashNode((Map)proxy)); } catch { sub.Skipped++; }
                }
                return;
            }
            if (root.ContainsKey("servers") && !root.ContainsKey("type") && !root.ContainsKey("outbounds")) {
                foreach (var server in (object[])root["servers"]) {
                    try { Add(sub,Sip008((Map)server)); } catch { sub.Skipped++; }
                }
                return;
            }
            if (root.ContainsKey("endpoints") || root.ContainsKey("outbounds")) {
                foreach (string field in new[]{"outbounds","endpoints"}) if (root.ContainsKey(field)) {
                    var children=root[field] as object[];
                    if (children==null) { sub.Skipped++; continue; }
                    foreach (var outbound in children) {
                        try { ReadOutbound((Map)outbound,Get(root,"remarks"),sub); } catch { sub.Skipped++; }
                    }
                }
            } else ReadOutbound(root,Get(root,"remarks"),sub);
        }
        static Map Sip008(Map raw)
        {
            var n=new Map(raw);
            n["type"]="shadowsocks"; n["tag"]=Get(raw,"remarks",Get(raw,"tag"));
            if (Get(n,"method")=="") throw new FormatException();
            return n;
        }
        static void ReadOutbound(Map raw,string title,VpnSubscription sub)
        {
            if (raw.ContainsKey("protocol")) {
                string type=Get(raw,"protocol");
                if (new[]{"freedom","blackhole","dns","loopback"}.Contains(type)) return;
                if (raw.ContainsKey("proxySettings")) throw new FormatException();
                var settings=(Map)raw["settings"];
                string field=(type=="vless" || type=="vmess") ? "vnext" : "servers";
                // Recent Xray versions also accept address, port and id in settings.
                var servers=settings.ContainsKey(field) ? (object[])settings[field] : new object[]{settings};
                foreach (var obj in servers) {
                    var server=obj as Map;
                    if (server==null) { sub.Skipped++; continue; }
                    var users=server.ContainsKey("users") ? server["users"] as object[] : new object[]{server};
                    if (users==null || users.Length==0) { sub.Skipped++; continue; }
                    foreach (var user in users) {
                        try { Add(sub,FromXray(raw,title,server,(Map)user)); } catch { sub.Skipped++; }
                    }
                }
                return;
            }
            if (!raw.ContainsKey("type") && raw.ContainsKey("method") && raw.ContainsKey("server")) raw=Sip008(raw);
            if (!Types.Contains(Get(raw,"type"))) {
                if (!new[]{"selector","urltest","direct","block","dns"}.Contains(Get(raw,"type"))) sub.Skipped++;
                return;
            }
            if (raw.ContainsKey("port") && !raw.ContainsKey("server_port") && raw.ContainsKey("name")) raw=ClashNode(raw);
            Add(sub,raw);
        }

        // Only the two transports compiled into our sing-box. Drop executable
        // paths, filesystem certificate options and less common plugin switches.
        static void SetBuiltinTransport(Map dest,string plugin,string raw)
        {
            plugin=plugin.ToLowerInvariant();
            if (plugin=="obfs" || plugin=="simple-obfs") plugin="obfs-local";
            bool obfs=plugin=="obfs-local";
            if (!obfs && plugin!="v2ray-plugin" || raw.Length>4096 || raw.Any(Char.IsControl) || raw.Contains("\\")) throw new FormatException();
            var options=new List<string>();
            var seen=new HashSet<string>();
            foreach (string part in raw.Split(new[]{';'},StringSplitOptions.RemoveEmptyEntries)) {
                var kv=part.Split(new[]{'='},2);
                string name=kv[0].Trim(),value=kv.Length==2 ? kv[1] : "";
                if (!seen.Add(name)) throw new FormatException();
                switch (name) {
                    case "obfs":
                        if (!obfs || value!="http" && value!="tls") throw new FormatException();
                        break;
                    case "obfs-host": case "host":
                        if (obfs!=(name=="obfs-host") || Uri.CheckHostName(value)==UriHostNameType.Unknown) throw new FormatException();
                        break;
                    case "mode":
                        if (obfs || value!="websocket" && value!="quic") throw new FormatException();
                        break;
                    case "path":
                        if (obfs || !value.StartsWith("/") || value.Contains("://")) throw new FormatException();
                        break;
                    case "tls":
                        if (obfs || !(value=="" || value=="true" || value=="1")) throw new FormatException();
                        options.Add("tls"); continue;
                    case "mux":
                        int count;
                        if (obfs || !Int32.TryParse(value,out count) || count<0 || count>128) throw new FormatException();
                        break;
                    default: throw new FormatException();
                }
                options.Add(name+"="+value);
            }
            dest["plugin"]=plugin;
            dest["plugin_opts"]=String.Join(";",options);
        }
        static void ClashBuiltinTransport(Map n,Map raw)
        {
            var plugin=Get(raw,"plugin");
            var opts=raw.ContainsKey("plugin-opts") ? (Map)raw["plugin-opts"] : new Map();
            var values=new List<string>();
            foreach (string key in opts.Keys) {
                if (Get(opts,key).Contains(";")) throw new FormatException();
                bool obfs=plugin=="obfs" || plugin=="obfs-local" || plugin=="simple-obfs";
                if (key=="tls" && !obfs) { if (Yes(opts,key)) values.Add("tls"); }
                else if (key=="skip-cert-verify" && !Yes(opts,key)) continue;
                else if (key=="mux" && !obfs) values.Add("mux="+(Yes(opts,key)?"1":"0"));
                else {
                    string name=obfs && key=="mode" ? "obfs" : obfs && key=="host" ? "obfs-host" : key;
                    values.Add(name+"="+Get(opts,key));
                }
            }
            SetBuiltinTransport(n,plugin,String.Join(";",values));
        }
        static string[] PortRanges(string input)
        {
            var result=new List<string>();
            foreach (string raw in input.Split(',')) {
                if (result.Count>=64) throw new FormatException();
                var pair=raw.Trim().Split('-',':');
                if (pair.Length>2) throw new FormatException();
                int first=Int32.Parse(pair[0]),last=Int32.Parse(pair.Last());
                if (first<1 || last>65535 || first>last) throw new FormatException();
                result.Add(first+":"+last);
            }
            return result.ToArray();
        }
        static void HoppingAddress(ref string address,Map options)
        {
            var m=Regex.Match(address,@":(?<ports>\d+(?:(?:-|,)\d+)+)/?$");
            if (!m.Success) return;
            string range=m.Groups["ports"].Value;
            options["mport"]=range;
            address=address.Substring(0,m.Index)+":"+range.Split('-',',')[0];
        }
        static void SetSpeed(Map n,Map options,string key,string output)
        {
            string s=Get(options,key).Trim();
            if (s=="") return;
            int mbps;
            if (Int32.TryParse(s,out mbps) && mbps>0 && mbps<=1000000) n[output]=mbps;
            else if (Regex.IsMatch(s,@"^\d+ ?[mM][bB]ps$")) n[output]=Int32.Parse(Regex.Match(s,@"^\d+").Value);
        }
        static void HysteriaOptions(Map node,Map q)
        {
            if (Get(q,"mport")!="") node["server_ports"]=PortRanges(Get(q,"mport"));
            string hop=Get(q,"hopinterval",Get(q,"hop-interval"));
            if (!String.IsNullOrEmpty(hop)) node["hop_interval"]=Regex.IsMatch(hop,@"^\d+$") ? hop+"s" : hop;
            SetSpeed(node,q,"upmbps","up_mbps"); SetSpeed(node,q,"downmbps","down_mbps");
            SetSpeed(node,q,"up","up_mbps"); SetSpeed(node,q,"down","down_mbps");
            if (Get(node,"type")=="hysteria") {
                if (Get(q,"protocol","udp")!="udp") throw new FormatException();
                if (Get(q,"auth")!="") node["auth_str"]=Get(q,"auth");
                if (Get(q,"auth-str")!="") node["auth_str"]=Get(q,"auth-str");
                if (Get(q,"obfs")!="") node["obfs"]=Get(q,"obfs");
                if (!node.ContainsKey("up_mbps")) node["up_mbps"]=10;
                if (!node.ContainsKey("down_mbps")) node["down_mbps"]=50;
            } else if (Get(q,"obfs")!="") node["obfs"]=new Map { {"type",Get(q,"obfs")},{"password",Get(q,"obfs-password")} };
        }
        static void EarlyData(Map transport,string supplied)
        {
            string path=Get(transport,"path","/");
            var query=Regex.Match(path,@"[?&]ed=(\d+)(?:&|$)");
            if (query.Success) {
                supplied=query.Groups[1].Value;
                string tail=path.Substring(query.Index+query.Length);
                transport["path"]=path.Substring(0,query.Index)+(tail.Length==0 ? "" : query.Value.Substring(0,1)+tail);
            }
            int value;
            if (Int32.TryParse(supplied,out value) && value>0 && value<=65535) {
                transport["max_early_data"]=value;
                if (!transport.ContainsKey("early_data_header_name")) transport["early_data_header_name"]="Sec-WebSocket-Protocol";
            }
        }
        internal static string ReadLocalFile(string path)
        {
            using (var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)) {
                if (stream.Length>Limit) throw new InvalidDataException("Профиль больше 2 МБ. Раздели список на части.");
                if (stream.Length<1) throw new InvalidDataException("В файле нет данных.");
                using (var reader=new StreamReader(stream,new UTF8Encoding(false,true),true)) {
                    string input=reader.ReadToEnd().Trim();
                    if (input.IndexOf('\0')>=0) throw new InvalidDataException("Выбери текстовый профиль VPN.");
                    return Unwrap(input);
                }
            }
        }
    }
}
