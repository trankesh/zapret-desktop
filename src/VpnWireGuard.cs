using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace ZapretDesktop
{
    internal static partial class VpnImport
    {
        static string WgKey(string value)
        {
            value=value.Trim().Replace('-','+').Replace('_','/');
            if (value.Length<43 || value.Length>44) throw new FormatException();
            byte[] data=Convert.FromBase64String(value.PadRight(44,'='));
            if (data.Length!=32 || data.All(b=>b==0)) throw new FormatException();
            return Convert.ToBase64String(data);
        }
        static IEnumerable<string> Items(object raw)
        {
            if (raw is string) return ((string)raw).Split(',').Select(s=>s.Trim()).Where(s=>s!="");
            return ((IList)raw).Cast<object>().Select(s=>s.ToString().Trim());
        }
        static string[] Networks(object value)
        {
            return Items(value).Select(item=>{
                var parts=item.Split('/');
                IPAddress address;
                if (parts.Length>2 || parts[0].Contains("%") || !IPAddress.TryParse(parts[0],out address)) throw new FormatException();
                int bits=address.GetAddressBytes().Length*8;
                int prefix=parts.Length==1 ? bits : Int32.Parse(parts[1],CultureInfo.InvariantCulture);
                if (prefix<0 || prefix>bits) throw new FormatException();
                return address+"/"+prefix;
            }).Distinct().Take(128).ToArray();
        }
        // Keep only a single peer and a userspace endpoint. Never execute hooks or
        // import adapter names, DNS changes, listen ports, routing tables or scripts.
        static Map SafeWireGuard(Map source)
        {
            string host=Get(source,"server").Trim('[',']');
            int port=Int32.Parse(Get(source,"server_port"));
            var addresses=Networks(source["local_address"]);
            var allowed=source.ContainsKey("allowed_ips") ? Networks(source["allowed_ips"]) : new[]{"0.0.0.0/0","::/0"};
            if (Uri.CheckHostName(host)==UriHostNameType.Unknown || port<1 || port>65535 || addresses.Length==0 || allowed.Length==0) throw new FormatException();
            var node=new Map { {"type","wireguard"},{"server",host},{"server_port",port},{"tag","vpn"},
                {"private_key",WgKey(Get(source,"private_key"))},{"peer_public_key",WgKey(Get(source,"peer_public_key"))},
                {"local_address",addresses},{"allowed_ips",allowed} };
            if (Get(source,"pre_shared_key")!="") node["pre_shared_key"]=WgKey(Get(source,"pre_shared_key"));
            int mtu=Int32.Parse(Get(source,"mtu","1408"));
            if (mtu<576 || mtu>9000) throw new FormatException();
            node["mtu"]=mtu;
            int keep=Int32.Parse(Get(source,"persistent_keepalive_interval","0"));
            if (keep<0 || keep>65535) throw new FormatException();
            if (keep>0) node["persistent_keepalive_interval"]=keep;
            if (source.ContainsKey("reserved")) {
                var value=source["reserved"];
                byte[] reserved=value is string && !((string)value).Contains(",") ?
                    Convert.FromBase64String((string)value) : Items(value).Select(s=>Byte.Parse(s)).ToArray();
                if (reserved.Length!=3) throw new FormatException();
                node["reserved"]=reserved.Select(x=>(int)x).ToArray();
            }
            return node;
        }
        internal static Map WireGuardEndpoint(Map raw)
        {
            var n=SafeWireGuard(raw);
            var peer=new Map { {"address",n["server"]},{"port",n["server_port"]},{"public_key",n["peer_public_key"]},{"allowed_ips",n["allowed_ips"]} };
            foreach (string key in new[]{"pre_shared_key","persistent_keepalive_interval","reserved"})
                if (n.ContainsKey(key)) peer[key]=n[key];
            return new Map { {"type","wireguard"},{"tag","vpn"},{"system",false},{"address",n["local_address"]},
                {"private_key",n["private_key"]},{"mtu",n["mtu"]},{"peers",new[]{peer}} };
        }
        static Map WireGuardProfile(Map raw)
        {
            if (!raw.ContainsKey("peers")) return raw;
            var peer=(Map)((IList)raw["peers"]).Cast<object>().Single();
            var n=new Map { {"tag",Get(raw,"tag")},{"type","wireguard"},{"server",Get(peer,"address",Get(peer,"server"))},
                {"server_port",Get(peer,"port",Get(peer,"server_port"))},{"local_address",raw.ContainsKey("address") ? raw["address"] : raw["local_address"]},
                {"private_key",raw["private_key"]},{"peer_public_key",peer["public_key"]},{"mtu",Get(raw,"mtu","1408")} };
            foreach (string k in new[]{"pre_shared_key","persistent_keepalive_interval","reserved","allowed_ips"}) if (peer.ContainsKey(k)) n[k]=peer[k];
            return n;
        }
        static Map WireGuardFile(string text)
        {
            var local=new Map(StringComparer.OrdinalIgnoreCase);
            var peer=new Map(StringComparer.OrdinalIgnoreCase);
            Map section=null;
            bool seen=false;
            foreach (string line in text.Split('\n')) {
                var row=line.Split('#')[0].Trim();
                if (row=="" || row.StartsWith(";")) continue;
                if (row.Equals("[Interface]",StringComparison.OrdinalIgnoreCase)) { section=local; continue; }
                if (row.Equals("[Peer]",StringComparison.OrdinalIgnoreCase)) {
                    if (seen) throw new FormatException();
                    seen=true; section=peer; continue;
                }
                var field=row.Split(new[]{'='},2);
                if (section==null || field.Length!=2) throw new FormatException();
                var key=field[0].Trim(); string value=field[1].Trim();
                if (section.ContainsKey(key) && (key.Equals("address",StringComparison.OrdinalIgnoreCase) || key.Equals("AllowedIPs",StringComparison.OrdinalIgnoreCase)))
                    value=section[key]+","+value;
                section[key]=value;
            }
            var ep=new Uri("udp://"+Get(peer,"Endpoint"));
            return new Map { {"type","wireguard"},{"private_key",local["PrivateKey"]},{"local_address",local["Address"]},
                {"mtu",Get(local,"MTU","1408")},{"server",ep.DnsSafeHost},{"server_port",ep.Port},{"peer_public_key",peer["PublicKey"]},
                {"pre_shared_key",Get(peer,"PresharedKey")},{"allowed_ips",peer["AllowedIPs"]},{"persistent_keepalive_interval",Get(peer,"PersistentKeepalive","0")} };
        }
        static Map WireGuardLink(string address,string label,Map query)
        {
            int at=address.LastIndexOf('@');
            if (at<0) throw new FormatException();
            var ep=new Uri("udp://"+address.Substring(at+1));
            int start=address.IndexOf("://",StringComparison.Ordinal)+3;
            var n=new Map { {"type","wireguard"},{"tag",label},{"server",ep.DnsSafeHost},{"server_port",ep.Port},
                {"private_key",Uri.UnescapeDataString(address.Substring(start,at-start))},
                {"local_address",Get(query,"address",Get(query,"ip"))},{"mtu",Get(query,"mtu","1408")},
                {"peer_public_key",Get(query,"publickey",Get(query,"public_key",Get(query,"peer_public_key")))},
                {"pre_shared_key",Get(query,"presharedkey",Get(query,"pre_shared_key",Get(query,"psk")))} };
            if (query.ContainsKey("reserved")) n["reserved"]=query["reserved"];
            if (query.ContainsKey("allowedips")) n["allowed_ips"]=query["allowedips"];
            if (query.ContainsKey("keepalive")) n["persistent_keepalive_interval"]=query["keepalive"];
            return n;
        }
        static Map WireGuardClash(Map raw)
        {
            if (raw.ContainsKey("peers") || raw.ContainsKey("dialer-proxy")) throw new FormatException();
            var addresses=new[]{Get(raw,"ip"),Get(raw,"ipv6")}.Where(s=>s!="").ToArray();
            var n=new Map { {"tag",Get(raw,"name")},{"type","wireguard"},{"server",raw["server"]},{"server_port",raw["port"]},
                {"private_key",raw["private-key"]},{"peer_public_key",raw["public-key"]},{"pre_shared_key",Get(raw,"pre-shared-key")},
                {"mtu",Get(raw,"mtu","1408")},{"local_address",addresses},{"persistent_keepalive_interval",Get(raw,"persistent-keepalive","0")} };
            if (raw.ContainsKey("allowed-ips")) n["allowed_ips"]=raw["allowed-ips"];
            if (raw.ContainsKey("reserved")) n["reserved"]=raw["reserved"];
            return n;
        }
    }
}
