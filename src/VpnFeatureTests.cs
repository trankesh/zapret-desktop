using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ZapretDesktop
{
    internal static partial class FeatureTests
    {
        // Never connects to a provider. Requests end here, including all redirects.
        sealed class SubscriptionFixture : HttpMessageHandler
        {
            internal readonly List<Uri> Visits=new List<Uri>();
            internal string Agent, Device, DeviceOs, Version, Model;
            internal readonly Queue<HttpResponseMessage> Responses=new Queue<HttpResponseMessage>();
            internal void Reply(int status,string data,params string[] headers)
            {
                var response=new HttpResponseMessage((HttpStatusCode)status) { Content=new StringContent(data,Encoding.UTF8) };
                for (int i=0;i<headers.Length;i+=2)
                    if (!response.Headers.TryAddWithoutValidation(headers[i],headers[i+1]))
                        response.Content.Headers.TryAddWithoutValidation(headers[i],headers[i+1]);
                Responses.Enqueue(response);
            }
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancel)
            {
                cancel.ThrowIfCancellationRequested();
                Visits.Add(request.RequestUri);
                Func<string,string> get=key=>request.Headers.Contains(key) ? request.Headers.GetValues(key).Single() : null;
                Device=get("x-hwid"); DeviceOs=get("x-device-os"); Version=get("x-ver-os"); Model=get("x-device-model");
                Agent=request.Headers.UserAgent.ToString();
                return Task.FromResult(Responses.Dequeue());
            }
            internal VpnSubscription Fetch(Uri uri,string alias=null,string id=null,string format=null)
            {
                return VpnImport.Fetch(this,uri,alias,id,format,CancellationToken.None).GetAwaiter().GetResult();
            }
        }

        static void SubscriptionTests(string directory)
        {
            const string address="https://feed.example/sub/private-token";
            const string server="trojan://demo@one.example:443#First";
            var origin=new Uri(address);
            string folder=Path.Combine(directory,"subscription-fixture");
            var list=new VpnProfiles();
            Check(!list.AutoSelect && !list.PingOnLaunch && !list.AutoRefresh && list.PingMethod==VpnPingMethod.ProxyGet && list.ProxyPing && !list.HeadProbe && !list.GoogleProbe && !list.AutoRecover && list.DeviceSeed==null,"offline defaults");
            list.EnsureSeed();
            var seed=list.DeviceSeed;
            var id=list.DeviceId(origin);
            list.EnsureSeed();
            Check(seed==list.DeviceSeed && id.Length==32 && list.DeviceId(new Uri("https://FEED.example:443/other"))==id &&
                list.DeviceId(new Uri("https://feed.example:9443/other"))!=id &&
                list.DeviceId(new Uri("https://other.example/other"))!=id,"stable per-origin device pseudonym");
            using (var fixture=new SubscriptionFixture()) {
                string body=Convert.ToBase64String(Encoding.UTF8.GetBytes("#subscription-userinfo: upload=1; total=11\n#profile-title: In body\n"+server));
                fixture.Reply(302,"","Location","/v2");
                fixture.Reply(200,body,"Profile-Title","base64:"+Convert.ToBase64String(Encoding.UTF8.GetBytes("Север")),
                    "Subscription-Userinfo","download=1536; upload=512; total=10240; expire=1924992000000",
                    "profile-update-interval","6","announce","base64:SGVsbG8=","support-url","https://support.example/",
                    "profile-web-page-url","file:///ignored");
                var sub=fixture.Fetch(origin);
                Check(fixture.Visits.Count==2 && fixture.Visits[1].AbsolutePath=="/v2" && sub.Url==address &&
                    fixture.Device==null && fixture.DeviceOs==null && fixture.Model==null && fixture.Version==null &&
                    fixture.Agent.Contains("ZapretDesktop/") && fixture.Agent.Contains("sing-box/"),"redirect, default agent, no implicit HWID");
                Check(sub.Name=="Север" && sub.Announcement=="Hello" && sub.SupportUrl=="https://support.example/" && sub.AccountUrl==null &&
                    sub.Used==2048 && sub.Total==10240 && sub.Expires==1924992000L && sub.HasUsage && sub.Usage.Contains("2 КБ"),"usage, date and trusted links");
                Check(sub.Hours==6 && !sub.Due(sub.UpdatedUtc+21599) && sub.Due(sub.UpdatedUtc+21600),"provider interval");
                sub.Interval=1;
                Check(sub.Due(sub.UpdatedUtc+3600) && !sub.Due(sub.UpdatedUtc+3599),"custom interval");
                sub.Interval=-1;
                Check(!sub.Due(sub.UpdatedUtc+9000000),"manual interval");
                fixture.Reply(200,server,"x-hwid-active","true","profile-title","Provider");
                var deviceSub=fixture.Fetch(origin,"Mine",id,"clash");
                Check(fixture.Device==id && fixture.DeviceOs=="Windows" && fixture.Model!=null && fixture.Version!=null &&
                    fixture.Agent.Contains("ClashMeta/") && deviceSub.SendHwid && deviceSub.HwidActive && deviceSub.Name=="Mine","explicit device headers");
                list.Replace(null,deviceSub);
                list.Selected=deviceSub.Nodes[0].Key;
                list.Favorites.Add(list.Selected);
                list.AutoRefresh=list.PingOnLaunch=list.AutoSelect=list.FavoritesOnly=list.GoogleProbe=list.AutoRecover=true;
                list.PingMethod=VpnPingMethod.ProxyHead;
                list.Save(folder);
                var encrypted=Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(folder,"vpn.dat")));
                Check(!encrypted.Contains(seed) && !encrypted.Contains(id) && !encrypted.Contains("private-token"),"encrypted profile protects device seed and token");
                var loaded=VpnProfiles.Load(folder);
                Check(loaded.DeviceId(origin)==id && loaded.Sources.Single().SendHwid && loaded.AutoSelect && loaded.AutoRefresh &&
                    loaded.PingOnLaunch && loaded.HeadProbe && loaded.GoogleProbe && loaded.AutoRecover && loaded.FavoritesOnly && loaded.Candidates().Single().Key==list.Selected,"encrypted preferences round trip");
                fixture.Reply(200,"#profile-title: List\n#subscription-userinfo: upload=5; download=6; total=0; expire=0\n"+server);
                var fallback=fixture.Fetch(origin,"",null,"links");
                Check(fallback.Name=="List" && fallback.Used==11 && !fallback.Expired && fallback.Total==0 && fallback.Usage.Contains("без лимита") &&
                    fixture.Device==null && !fixture.Agent.Contains("sing-box/"),"inline metadata and links response format");
                fixture.Reply(200,server,"Content-Disposition","attachment; filename=\"Favorite.yaml\"");
                Check(fixture.Fetch(origin).Name=="Favorite","provider filename");
                foreach (string to in new[]{"https://foreign.example/key","http://feed.example/file","https://user@feed.example/file","https://feed.example:9443/sub"}) {
                    int requests=fixture.Visits.Count;
                    fixture.Reply(302,"","Location",to);
                    Throws(()=>fixture.Fetch(origin,"",id),"unsafe redirect");
                    Check(fixture.Visits.Count==requests+1,"no second request to unsafe target");
                }
                foreach (string flag in new[]{"x-hwid-not-supported","x-hwid-active","x-hwid-limit","x-hwid-max-devices-reached"}) {
                    fixture.Reply(404,"",""+flag,"true");
                    string reason=null;
                    try { fixture.Fetch(origin); } catch (InvalidDataException ex) { reason=ex.Message; }
                    Check(reason!=null && (reason.Contains("HWID") || reason.Contains("Лимит")) && !reason.Contains("private-token"),"device errors without credentials");
                }
                int attempts=fixture.Visits.Count;
                fixture.Reply(200,"{\"outbounds\":[{\"type\":\"unsupported\"}]}");
                fixture.Reply(200,server);
                var auto=fixture.Fetch(origin);
                Check(fixture.Visits.Count==attempts+2 && auto.Format==null && auto.ResponseFormat=="links" && !fixture.Agent.Contains("sing-box/"),"retry alternate response format once on unusable config");
                fixture.Reply(200,server);
                VpnImport.Fetch(fixture,origin,"",null,null,CancellationToken.None,auto.ResponseFormat).GetAwaiter().GetResult();
                Check(!fixture.Agent.Contains("sing-box/"),"reuse successful response format");
                attempts=fixture.Visits.Count;
                fixture.Reply(200,"{\"outbounds\":[]}");
                Throws(()=>fixture.Fetch(origin,"",null,"clash"),"explicit format has no fallback");
                Check(fixture.Visits.Count==attempts+1,"explicit format request count");
                fixture.Reply(429,"temporary");
                Throws(()=>fixture.Fetch(origin),"throttled subscription");
                fixture.Reply(200,"<!DOCTYPE html><body>captcha</body>");
                Throws(()=>fixture.Fetch(origin),"provider web page");
                Check(loaded.Current.Name=="First" && loaded.Sources.Count==1,"failed subscription does not overwrite servers");
                var next=VpnImport.Parse(server.Replace("#First","#Renamed")+"\ntrojan://other@two.example:443#Two","",address);
                loaded.Replace(loaded.Sources.Single(),next);
                Check(loaded.Current.Name=="Renamed" && loaded.Candidates().Single().Name=="Renamed","favorites and selection follow rename");
                var alternate=VpnImport.Parse("trojan://second@third.example:443#Three","Another",null);
                loaded.Replace(null,alternate);
                var copy=loaded.Copy();
                copy.FavoritesOnly=false;
                Check(copy.Candidates().Length==2 && loaded.Candidates().Length==1,"auto selection stays in chosen subscription");
                var rotated=VpnImport.Parse(server,"Updated","https://new.example/changed-key");
                Check(copy.ImportTarget(null,"https://FEED.example/sub/private-token#display")==next &&
                    copy.ImportTarget(null,"https://feed.example/sub/private-token?user=two")==null &&
                    copy.ImportTarget(alternate,rotated.Url)==alternate,"detect same subscription and preserve distinct keys");
                Throws(()=>copy.ImportTarget(alternate,address),"prevent replacing another existing subscription");
                var replacement=copy.Copy();
                replacement.Replace(next,rotated);
                Check(replacement.Current==rotated.Nodes[0] && replacement.Favorites.Contains(replacement.Current.Key) &&
                    !replacement.Sources[0].SendHwid && !replacement.Sources.Contains(next),"explicit replacement preserves matching selection without sharing HWID");
                Throws(()=>replacement.ImportTarget(next,address),"stale editor");
                var exhausted=next.Copy(); exhausted.Stats("upload=0; download=22; total=21");
                replacement=copy.Copy(); replacement.Replace(next,exhausted);
                Check(replacement.Candidates().Length==0 && replacement.Current!=null,"quota prevents automatic switching only");
                exhausted.Stats("total=0; expire=1");
                Check(replacement.Candidates().Length==0,"expired subscription excluded from auto selection");
                var health=new VpnHealth();
                var current=loaded.Current;
                Check(!health.Due(current,10) && !health.Due(current,129) && health.Due(current,130),"health opt-in interval");
                Check(!health.Report(false,130) && !health.Due(current,154) && health.Due(current,155),"single failure does not switch");
                Check(!health.Report(true,155) && !health.Due(current,156) && !health.Report(false,275) && health.Report(false,300),"consecutive failures only");
                Check(!health.Due(current,599) && health.Due(current,600) && !health.Due(alternate.Nodes[0],601),"cooldown and manual change");
                Check(VpnHealth.Alternatives(loaded,current,n=>0).Length==0 && VpnHealth.Alternatives(copy,current,n=>0).Single().Name=="Two",
                    "recovery respects favorites and never changes subscriptions");
                Check(VpnHealth.Alternatives(loaded,alternate.Nodes[0],n=>0).Length==0,"ignore changed server during background checks");
                copy.Replace(next,null);
                Check(copy.Selected==null && copy.Favorites.Count==0 && copy.Candidates().Length==0 && loaded.Current!=null,"no implicit cross-provider failover");
                var counters=new VpnSubscription();
                counters.Stats("upload=-1; download=not-a-number; total=-1; expire=999999999999999");
                Check(!counters.HasUsage && counters.Expires==null && counters.Total==null,"bad counters do not fabricate usage");
                counters.Stats("upload=9223372036854775807; download=10; expire=1");
                Check(counters.Used==Int64.MaxValue && counters.Expired,"counter saturation and expiration");
            }
            Uri parsed;
            Check(!VpnImport.TryHttps("https://[::1]/key",out parsed) && !VpnImport.TryHttps("https://192.168.10.1/sub",out parsed) &&
                !VpnImport.TryHttps("https://localhost/sub",out parsed) && !VpnImport.TryHttps("http://feed.example/sub",out parsed) &&
                !VpnImport.TryHttps("https://user:pass@feed.example/key",out parsed),"reject unsafe subscription URLs");
            Check(VpnImport.Unwrap("happ://add/"+address)==address && VpnImport.Unwrap("clash://install-config?url="+Uri.EscapeDataString(address)+"&name=ignored")==address &&
                VpnImport.Unwrap("v2raytun://import/"+address)==address && VpnImport.Unwrap("hiddify://import/"+address)==address,"subscription deep links");
            Throws(()=>VpnImport.Unwrap("happ://crypt5/opaque"),"proprietary encrypted input");
            foreach (string ip in new[]{"0.0.0.0","100.64.0.1","127.1.2.3","169.254.169.254","172.16.0.1","198.18.1.2","::1","fc00::1","fe80::1","::ffff:10.0.0.1","2002:7f00:1::","2001:db8::1"})
                Check(!ServerLatency.Public(IPAddress.Parse(ip)),"never probe internal address "+ip);
            Task.Run((Func<Task>)LatencyFixture).GetAwaiter().GetResult();
            ExtendedProfiles(folder);
        }
        static string SplitProfile()
        {
            return VpnProfiles.Json.Serialize(new {
                protocol="vless",settings=new {address="upload.example",port=443,id="c4db71d2-8d3c-4cfd-aef4-3c33d96bc8af",encryption="none"},
                streamSettings=new { network="xhttp",security="tls",tlsSettings=new {serverName="upload.example"},
                    xhttpSettings=new {mode="packet-up",path="/up",extra=new {
                        xPaddingBytes="100-200",downloadSettings=new {
                            network="xhttp",address="download.example",port=8443,security="tls",
                            tlsSettings=new {serverName="down.example",alpn=new[]{"h2"}},
                            xhttpSettings=new {path="/down",host="down.example"},
                            sockopt=new {interfaceName="untrusted-interface"}
                        }
                    }}
                }
            });
        }
        static void SplitTransportTests()
        {
            string json=SplitProfile();
            var node=VpnImport.Parse(json,"",null).Nodes.Single();
            string config=VpnConfiguration.Worker(node,21002,"local",false);
            Check(config.Contains("downloadSettings") && config.Contains("download.example") && config.Contains("/down") &&
                config.Contains("100-200") && !config.Contains("untrusted-interface"),"XHTTP split downstream settings");
            Throws(()=>VpnImport.Parse(json.Replace("packet-up","stream-one"),"",null),"single stream cannot have downstream");
            Throws(()=>VpnImport.Parse(json.Replace("download.example","127.0.0.1"),"",null),"private secondary target");
            Throws(()=>VpnImport.Parse(json.Replace("interfaceName","dialerProxy"),"",null),"download proxy chain");
            Throws(()=>VpnImport.Parse(json.Replace("\"alpn\":[\"h2\"]","\"allowInsecure\":true"),"",null),"download TLS verification required");
            Throws(()=>VpnImport.Parse(json.Replace("\"alpn\":[\"h2\"]","\"masterKeyLog\":\"file\""),"",null),"download cannot load file options");
            Throws(()=>VpnImport.Parse(json.Replace("\"host\":\"down.example\"","\"downloadSettings\":{}"),"",null),"no recursive download profiles");
            string extra="{\"downloadSettings\":{\"address\":\"secondary.example\",\"port\":443,\"network\":\"splithttp\",\"security\":\"tls\",\"splithttpSettings\":{\"path\":\"/data\"}}}";
            string uri="vless://c4db71d2-8d3c-4cfd-aef4-3c33d96bc8af@edge.example:443?security=tls&type=xhttp&path=%2Fu&extra="+Uri.EscapeDataString(extra);
            var fromLink=VpnImport.Parse(uri,"",null).Nodes.Single();
            Check(VpnConfiguration.Worker(fromLink,21002,"local",false).Contains("secondary.example"),"XHTTP share URI extra");
        }

        static string[] AdditionalProfiles()
        {
            string key=Convert.ToBase64String(Enumerable.Repeat((byte)11,32).ToArray());
            string peer=Convert.ToBase64String(Enumerable.Repeat((byte)22,32).ToArray());
            const string id="c4db71d2-8d3c-4cfd-aef4-3c33d96bc8af";
            return new[]{
                "hysteria://hy.example:8443?auth=fixture&upmbps=8&downmbps=40#Hy",
                "hysteria2://demo@hy.example:4440-4480,4500?obfs=salamander&obfs-password=demo&hopinterval=30#Ports",
                "https://user:pass@proxy.example:8443#HTTPS",
                "socks4a://account@proxy.example:1080#SOCKS4a",
                "vmess://auto:"+id+"@proxy.example:443?security=tls&type=ws&path=%2Fa%3Fed%3D2048#VMess",
                "{\"servers\":[{\"remarks\":\"Example\",\"server\":\"ss.example\",\"server_port\":9999,\"method\":\"aes-128-gcm\",\"password\":\"sample\",\"plugin\":\"\"}]}",
                "{\"protocol\":\"vless\",\"settings\":{\"address\":\"flat.example\",\"port\":443,\"id\":\""+id+"\",\"encryption\":\"none\"},\"streamSettings\":{\"network\":\"raw\",\"security\":\"tls\"}}",
                "{\"protocol\":\"vless\",\"settings\":{\"vnext\":[{\"address\":\"group.example\",\"port\":443,\"users\":[{\"id\":\""+id+"\"},{\"id\":\"47987a00-62b9-41e6-ba56-7af03be92f05\"}]}]}}",
                "proxies:\n  - {name: Two, type: vless, uuid: "+id+", server: edge.example, port: 443, tls: true, network: ws, ws-opts: {path: /ws, max-early-data: 2048}}",
                "proxies:\n  - {name: Three, type: tuic, uuid: "+id+", password: demo, server: edge.example, port: 443, congestion-controller: bbr, udp-relay-mode: native}",
                "[Interface]\nPrivateKey="+key+"\nAddress=10.4.0.2/32, fd00::4/128\nPostUp=untrusted-command\nDNS=192.168.10.1\n[Peer]\nPublicKey="+peer+"\nAllowedIPs=0.0.0.0/0, ::/0\nEndpoint=203.0.113.5:51820\nPersistentKeepalive=20",
                "wireguard://"+key+"@203.0.113.7:51820?publickey="+peer+"&address=10.4.0.4%2F32&reserved=1%2C2%2C3#Peer",
                "{\"endpoints\":[{\"type\":\"wireguard\",\"system\":true,\"name\":\"untrusted-interface\",\"address\":[\"10.4.0.5/32\"],\"private_key\":\""+key+"\",\"peers\":[{\"address\":\"203.0.113.8\",\"port\":51820,\"public_key\":\""+peer+"\",\"allowed_ips\":[\"0.0.0.0/0\"]}]}]}",
                "proxies:\n  - {name: WG, type: wireguard, server: 203.0.113.9, port: 51820, ip: 10.4.0.6, private-key: '"+key+"', public-key: '"+peer+"'}",
                "vless://"+id+"@edge.example:443?security=tls&type=httpupgrade&host=edge.example&path=%2Fpath",
                "vless://"+id+"@edge.example:443?security=tls&type=grpc&serviceName=profile",
                "vless://"+id+"@edge.example:443?security=tls&type=h2&host=edge.example&path=%2Fh2",
                "vless://"+id+"@edge.example:443?security=tls&type=ws&path=%2Fsocket%3Fed%3D256",
                "ss://YWVzLTEyOC1nY206ZGVtbw@example.org:443/?plugin=obfs-local%3Bobfs%3Dtls%3Bobfs-host%3Dexample.org#Transport",
                "ss://YWVzLTEyOC1nY206ZGVtbw@example.org:443/?plugin=v2ray-plugin%3Btls%3Bhost%3Dexample.org%3Bpath%3D%2Fws#Web",
                "proxies:\n  - {name: SS, type: ss, server: edge.example, port: 443, cipher: aes-128-gcm, password: test, plugin: obfs, plugin-opts: {mode: http, host: example.org}}"
            };
        }

        static void QrImport(string folder)
        {
            const string address="https://feed.example/qr-private-token";
            var lib=VpnQr.Library.Value;
            dynamic writer=Activator.CreateInstance(lib.GetType("ZXing.BarcodeWriterPixelData",true));
            writer.Format=(dynamic)Enum.Parse(lib.GetType("ZXing.BarcodeFormat",true),"QR_CODE");
            writer.Options.Width=300;
            writer.Options.Height=300;
            dynamic code=writer.Write("happ://add/"+address);
            int w=code.Width,h=code.Height;
            byte[] pixels=code.Pixels;
            var bitmap=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,pixels,w*4);
            bitmap.Freeze();
            Check(Task.Run(()=>VpnQr.Decode(bitmap)).GetAwaiter().GetResult()==address,"clipboard QR decoded in background");
            string file=Path.Combine(folder,"synthetic.PNG");
            var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream=File.Create(file)) png.Save(stream);
            Check(VpnQr.IsImage(file) && VpnQr.ReadFile(file)==address,"offline PNG import");
            for (int i=0;i<pixels.Length;i+=4) if (pixels[i]==255) Array.Clear(pixels,i,4);
            Check(VpnQr.Decode(BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,pixels,w*4))==address,"transparent QR background");
            Array.Clear(pixels,0,pixels.Length);
            Throws(()=>VpnQr.Decode(BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,pixels,w*4)),"blank QR");
            using (var stream=File.Create(file)) stream.SetLength(8388609);
            Throws(()=>VpnQr.ReadFile(file),"oversize QR");
        }

        static void ExtendedProfiles(string directory)
        {
            var profiles=new VpnProfiles();
            int i=0;
            foreach (string input in AdditionalProfiles()) {
                var sub=VpnImport.Parse(input,"additional-"+(++i),null);
                Check(sub.Nodes.Count==(input.Contains("group.example") ? 2 : 1) && sub.Skipped==0,"extra format "+i);
                profiles.Replace(null,sub);
            }
            string folder=Path.Combine(directory,"more");
            profiles.Save(folder);
            QrImport(folder);
            SplitTransportTests();
            foreach (var item in VpnProfiles.Load(folder).Sources.SelectMany(s=>s.Nodes)) {
                string text=VpnConfiguration.Worker(item,21100,"test",false);
                Check(!text.Contains("untrusted-") && !text.Contains("192.168.10.1") && !text.Contains("\"system\":true"),"never import provider hooks and adapter settings");
                if (item.Protocol=="WireGuard") Check(text.Contains("\"system\":false") && text.Contains("\"endpoints\""),"userspace endpoint");
            }
            string file=Path.Combine(folder,"test.conf");
            File.WriteAllText(file,AdditionalProfiles()[10],new UTF8Encoding(true));
            Check(VpnImport.Parse(VpnImport.ReadLocalFile(file),"",null).Nodes.Single().Datagram,"local file with BOM");
            File.WriteAllBytes(file,new byte[2097153]);
            Throws(()=>VpnImport.ReadLocalFile(file),"oversize local profile");
            Throws(()=>VpnImport.Parse(AdditionalProfiles()[10]+"\n[Peer]\nPublicKey=ignored","",null),"ambiguous WireGuard routing");
            Throws(()=>VpnImport.Parse("hy2://pass@one.example:443?insecure=true","",null),"no certificate bypass");
            Throws(()=>VpnImport.Parse("trojan://pass@one.example:443?allowInsecure=1","",null),"no TLS bypass");
            Throws(()=>VpnImport.Parse("hysteria2://pass@one.example:99999-100000#invalid","",null),"invalid hopping range");
            const string ss="ss://YWVzLTEyOC1nY206ZGVtbw@example.org:443/?plugin=";
            Throws(()=>VpnImport.Parse(ss+"v2ray-plugin%3Bcert%3Da.pem","",null),"reject plugin filesystem cert");
            Throws(()=>VpnImport.Parse(ss+"custom-executable","",null),"reject external plugins");
            string split=Convert.ToBase64String(Encoding.UTF8.GetBytes(VpnLinks()),Base64FormattingOptions.InsertLineBreaks).TrimEnd('=');
            Check(VpnImport.Parse(split,"",null).Nodes.Count==8,"wrapped Base64 without padding");
        }
        static async Task LatencyFixture()
        {
            var sub=VpnImport.Parse("trojan://a@one.example:443#One\ntrojan://b@one.example:443#Two\ntrojan://c@two.example:443#Three\ntrojan://d@three.example:443#Four","Local",null);
            var nodes=sub.Nodes.ToArray();
            int probes=0,done=0;
            var values=await VpnChoice.Measure(nodes,async (n,t)=>{
                Interlocked.Increment(ref probes); await Task.Delay(1,t);
                if (n.Name=="Four") throw new IOException();
                return n.Name=="Three" ? 11 : 17;
            },(node,ms)=>done++,CancellationToken.None);
            Check(probes==3 && done==4 && values.Count==4 && values[nodes[3].Key]<0 && values[nodes[1].Key]==17,"deduplicated pings, progress and isolated errors");
            Check(VpnChoice.Fastest(nodes,values,nodes[0].Key)==nodes[2] &&
                VpnChoice.Fastest(nodes.Take(2),values,nodes[1].Key)==nodes[1] &&
                VpnChoice.Fastest(nodes.Skip(3),values,null)==null,"lowest positive latency and ties");
            Check(VpnCore.ProbeUrl(false).Host=="cp.cloudflare.com" && VpnCore.ProbeUrl(true).Host=="www.gstatic.com","only preconfigured test hosts");
            using (var partial=new CancellationTokenSource()) {
                int emitted=0;
                var first=await VpnChoice.Measure(nodes,(n,t)=>Task.FromResult(16),(node,ms)=>{ emitted++; partial.Cancel(); },partial.Token);
                Check(first.Count==2 && emitted==2 && first[nodes[0].Key]==16 && first[nodes[1].Key]==16,
                    "stop preserves completed probes for aliases without checking other servers");
            }
            using (var stop=new CancellationTokenSource()) {
                stop.Cancel();
                var result=await VpnChoice.Measure(nodes,(n,t)=>{probes++; return Task.FromResult(1);},null,stop.Token);
                Check(result.Count==0 && probes==3,"cancelled measurement");
            }
        }
    }
}
