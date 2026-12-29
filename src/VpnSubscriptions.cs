using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ZapretDesktop
{
    internal static class VpnTime
    {
        internal static long Now { get { return DateTimeOffset.UtcNow.ToUnixTimeSeconds(); } }
        internal static string Date(long value)
        {
            return DateTimeOffset.FromUnixTimeSeconds(value).LocalDateTime.ToString("dd.MM.yyyy");
        }
        internal static string Bytes(long bytes)
        {
            string[] units={"Б","КБ","МБ","ГБ","ТБ","ПБ","ЭБ"};
            double n=bytes; int i=0;
            while (n>=1024 && i<units.Length-1) { n/=1024; i++; }
            return n.ToString(n<10 ? "0.##" : "0.#",CultureInfo.GetCultureInfo("ru-RU"))+" "+units[i];
        }
    }

    internal sealed partial class VpnSubscription
    {
        public long UpdatedUtc { get; set; }
        public long? Uploaded { get; set; }
        public long? Downloaded { get; set; }
        public long? Total { get; set; }
        public long? Expires { get; set; }
        public string SupportUrl { get; set; }
        public string AccountUrl { get; set; }
        public string Alias { get; set; }
        public bool SendHwid { get; set; }
        public string Format { get; set; }
        public string ResponseFormat { get; set; }
        public int Interval { get; set; } // 0 provider recommendation, -1 manual
        public bool HwidActive { get; set; }
        Dictionary<string,VpnNode> index;
        internal Dictionary<string,VpnNode> Index { get { return index ?? (index=Nodes.ToDictionary(n=>n.Key)); } }
        internal long Used { get { return (long)Math.Min((decimal)Int64.MaxValue,(decimal)(Uploaded ?? 0)+(Downloaded ?? 0)); } }
        internal bool HasUsage { get { return Uploaded.HasValue || Downloaded.HasValue; } }
        internal bool Expired { get { return Expires>0 && Expires<=VpnTime.Now; } }
        internal int Hours { get { return Interval>0 ? Interval : (RefreshHours>0 && RefreshHours<=720 ? RefreshHours : 12); } }
        internal bool Due(long now)
        {
            return !String.IsNullOrEmpty(Url) && Interval>=0 && (UpdatedUtc<=0 || UpdatedUtc>now || now-UpdatedUtc>=Hours*3600L);
        }
        internal string UsageText()
        {
            var fields=new List<string>();
            if (HasUsage) fields.Add(VpnTime.Bytes(Used)+(Total>0 ? " из "+VpnTime.Bytes(Total.Value) : Total==0 ? " · без лимита" : " использовано"));
            else if (Total>0) fields.Add("Лимит "+VpnTime.Bytes(Total.Value));
            if (Expires>0) fields.Add((Expired ? "Истекла " : "до ")+VpnTime.Date(Expires.Value));
            return String.Join(" · ",fields);
        }
        internal void Stats(string value)
        {
            foreach (var piece in value.Split(';',',')) {
                string[] kv=piece.Split('=');
                long count;
                if (kv.Length!=2 || !Int64.TryParse(kv[1].Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out count)) continue;
                switch (kv[0].Trim().ToLowerInvariant()) {
                    case "upload": Uploaded=count; break;
                    case "download": Downloaded=count; break;
                    case "total": Total=count; break;
                    case "expire":
                        if (count>=1000000000000L && count<253402300800000L) count/=1000;
                        if (count<253402300800L) Expires=count;
                        break;
                }
            }
            Usage=UsageText();
        }
        internal VpnSubscription Copy() { return (VpnSubscription)MemberwiseClone(); }
    }

    internal sealed partial class VpnProfiles
    {
        public bool PingOnLaunch { get; set; }
        // Enum zero covers both new profiles and older profiles without a method.
        public VpnPingMethod PingMethod { get; set; }
        internal bool HeadProbe { get { return PingMethod==VpnPingMethod.ProxyHead; } }
        internal bool ProxyPing { get { return PingMethod==VpnPingMethod.ProxyGet || HeadProbe; } }
        public bool GoogleProbe { get; set; }
        public bool AutoSelect { get; set; }
        public bool AutoRecover { get; set; }
        public bool AutoRefresh { get; set; }
        public bool FavoritesOnly { get; set; }
        public string DeviceSeed { get; set; }
        public List<string> Favorites { get; set; }
        internal VpnProfiles Copy()
        {
            var next=(VpnProfiles)MemberwiseClone();
            next.Sources=Sources.ToList();
            next.Favorites=Favorites.ToList();
            return next;
        }
        internal VpnSubscription SourceOf(string key) { return key==null ? null : Sources.FirstOrDefault(s=>s.Index.ContainsKey(key)); }
        internal VpnNode[] Candidates()
        {
            var source=SourceOf(Selected);
            // No silent cross-provider change if a refresh removed the selected node.
            if (source==null || source.Expired || source.Total>0 && source.Used>=source.Total) return new VpnNode[0];
            if (!FavoritesOnly) return source.Nodes.ToArray();
            var allowed=new HashSet<string>(Favorites);
            return source.Nodes.Where(n=>allowed.Contains(n.Key)).ToArray();
        }
        internal VpnSubscription ImportTarget(VpnSubscription requested,string input)
        {
            if (requested!=null && !Sources.Contains(requested))
                throw new InvalidDataException("Список уже изменился. Открой подписку заново.");
            Uri address;
            if (!VpnImport.TryHttps(input,out address)) return requested;
            var existing=Sources.FirstOrDefault(source=>{
                Uri previous;
                return VpnImport.TryHttps(source.Url,out previous) &&
                    previous.GetLeftPart(UriPartial.Query)==address.GetLeftPart(UriPartial.Query);
            });
            if (existing!=null && requested!=null && existing!=requested)
                throw new InvalidDataException("Эта ссылка уже относится к другой подписке. Обнови её в списке.");
            return requested ?? existing;
        }
        static Func<VpnNode,string> SelectionMap(VpnSubscription next)
        {
            if (next==null) return n=>null;
            // Build each lookup at most once per replacement. A provider changing
            // all titles or rotating a URL must not cause N×N JSON serializations.
            Func<VpnNode,string> signature=n=>Json.Serialize(n.Outbound);
            Func<VpnNode,string> endpoint=n=>n.Protocol+"\n"+n.Outbound["server"]+"\n"+n.Outbound["server_port"];
            var byConfig=new Lazy<ILookup<string,VpnNode>>(()=>next.Nodes.ToLookup(signature));
            var byEndpoint=new Lazy<ILookup<string,VpnNode>>(()=>next.Nodes.ToLookup(endpoint));
            return node=>{
                VpnNode exact;
                if (next.Index.TryGetValue(node.Key,out exact) && exact.SameSettings(node.Outbound)) return node.Key;
                var unchanged=byConfig.Value[signature(node)].Take(2).ToArray();
                if (unchanged.Length==1) return unchanged[0].Key;
                if (exact!=null) return exact.Key;
                var renamed=byEndpoint.Value[endpoint(node)].Take(2).ToArray();
                return renamed.Length==1 ? renamed[0].Key : null;
            };
        }
        internal void Validate()
        {
            if (Sources==null || Sources.Any(s=>s==null || s.Nodes==null || s.Nodes.Count==0 || s.Nodes.Any(n=>n==null || String.IsNullOrEmpty(n.Key) || n.Outbound==null)))
                throw new InvalidDataException();
            if (!Enum.IsDefined(typeof(VpnPingMethod),PingMethod)) PingMethod=VpnPingMethod.ProxyGet;
            if (Favorites==null) Favorites=new List<string>();
            var known=new HashSet<string>();
            foreach (var source in Sources) {
                if (source.Index.Count!=source.Nodes.Count || source.Expires>=253402300800L || source.Nodes.Any(n=>!known.Add(n.Key)) ||
                    source.Interval < -1 || source.Interval>720 || source.Uploaded<0 || source.Downloaded<0 || source.Total<0 || source.Expires<0)
                    throw new InvalidDataException();
                if (source.SendHwid && (String.IsNullOrEmpty(DeviceSeed) || Convert.FromBase64String(DeviceSeed).Length!=32))
                    throw new InvalidDataException();
                DateTime old;
                if (source.UpdatedUtc==0 && DateTime.TryParseExact(source.Updated,"dd.MM.yyyy HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.AssumeLocal,out old))
                    source.UpdatedUtc=new DateTimeOffset(old).ToUnixTimeSeconds();
            }
            Favorites=Favorites.Where(k=>known.Contains(k)).Distinct().ToList();
            if (Current==null) Selected=null;
        }
        // Per-origin pseudonym. The seed is only written to the DPAPI-protected profile.
        internal string DeviceId(Uri endpoint)
        {
            if (String.IsNullOrEmpty(DeviceSeed)) throw new InvalidOperationException("Сначала сохрани настройки устройства.");
            using (var hmac=new HMACSHA256(Convert.FromBase64String(DeviceSeed))) {
                var bytes=hmac.ComputeHash(Encoding.UTF8.GetBytes(endpoint.IdnHost.ToLowerInvariant()+":"+endpoint.Port));
                return BitConverter.ToString(bytes,0,16).Replace("-","").ToLowerInvariant();
            }
        }
        internal void EnsureSeed()
        {
            if (!String.IsNullOrEmpty(DeviceSeed)) return;
            var bytes=new byte[32];
            using (var rng=RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            DeviceSeed=Convert.ToBase64String(bytes);
            Array.Clear(bytes,0,bytes.Length);
        }
    }

    internal static partial class VpnImport
    {
        internal static string StableKey(string identity)
        {
            using (var sha=SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(identity)));
        }

        static readonly string[] Fields={"profile-title","profile-update-interval","subscription-userinfo","announce","profile-web-page-url","support-url"};
        static void Metadata(VpnSubscription sub,string key,string value)
        {
            if (String.IsNullOrWhiteSpace(value)) return;
            value=value.Trim();
            switch (key.ToLowerInvariant()) {
                case "subscription-userinfo": sub.Stats(value); break;
                case "announce": sub.Announcement=Field(value); break;
                case "profile-title": if (Field(value)!="") sub.Name=Field(value); break;
                case "profile-update-interval":
                    int hours;
                    if (Int32.TryParse(value,out hours) && hours>0 && hours<=720) sub.RefreshHours=hours;
                    break;
                case "support-url": case "profile-web-page-url":
                    Uri uri;
                    if (TryHttps(value,out uri)) {
                        if (key.Equals("support-url",StringComparison.OrdinalIgnoreCase)) sub.SupportUrl=uri.AbsoluteUri;
                        else sub.AccountUrl=uri.AbsoluteUri;
                    }
                    break;
            }
        }

        static string ReadMetadata(string text,VpnSubscription sub)
        {
            text=text.Trim().TrimStart('\uFEFF').TrimStart();
            if (!text.StartsWith("#")) return text;
            int i=0;
            while (i<text.Length && text[i]=='#') {
                int end=text.IndexOf('\n',i);
                if (end<0) end=text.Length;
                string row=text.Substring(i+1,end-i-1);
                int split=row.IndexOf(':');
                if (split>0) Metadata(sub,row.Substring(0,split).Trim(),row.Substring(split+1));
                i=end;
                while (i<text.Length && Char.IsWhiteSpace(text[i])) i++;
            }
            return text.Substring(i);
        }

        internal static string Unwrap(string input)
        {
            input=(input ?? "").Trim().TrimStart('\uFEFF').Trim();
            if (input.Length>Limit) throw new InvalidDataException("Список больше 2 МБ. Раздели его на несколько частей.");
            if (Regex.IsMatch(input,@"^happ://crypt",RegexOptions.IgnoreCase))
                throw new InvalidDataException("Эта ссылка зашифрована для Happ. Запроси у провайдера обычную HTTPS-ссылку на подписку.");
            var match=Regex.Match(input,@"^(?:happ://add/|v2raytun://import/|hiddify://import/|hiddify://install-sub\?url=|sing-box://import-remote-profile\?url=|clash(?:-meta)?://install-config\?url=)(.+)$",RegexOptions.IgnoreCase);
            if (match.Success) {
                string body=match.Groups[1].Value;
                if (match.Value.Substring(0,match.Groups[1].Index).EndsWith("?url=",StringComparison.OrdinalIgnoreCase)) body=body.Split('&')[0];
                if (body.StartsWith("https%3A",StringComparison.OrdinalIgnoreCase)) body=Uri.UnescapeDataString(body);
                Uri unused;
                if (!TryHttps(body,out unused)) throw new InvalidDataException("В ссылке импорта нужен обычный адрес HTTPS.");
                input=body;
            }
            return input;
        }

        internal static bool TryHttps(string input,out Uri uri)
        {
            uri=null;
            if (String.IsNullOrWhiteSpace(input) || input.Length>8192 || input.Any(c=>Char.IsControl(c) || Char.IsWhiteSpace(c)) ||
                !Uri.TryCreate(input,UriKind.Absolute,out uri) || uri.Scheme!="https" || uri.IsLoopback ||
                uri.UserInfo.Length!=0 || uri.HostNameType==UriHostNameType.Unknown || input.Contains("\\") || uri.Port==0 ||
                uri.IdnHost.TrimEnd('.').EndsWith(".localhost",StringComparison.OrdinalIgnoreCase) ||
                uri.IdnHost.TrimEnd('.').EndsWith(".local",StringComparison.OrdinalIgnoreCase)) return false;
            IPAddress ip;
            return !IPAddress.TryParse(uri.DnsSafeHost,out ip) || ServerLatency.Public(ip);
        }
        static bool HeaderFlag(HttpResponseMessage response,string name)
        {
            IEnumerable<string> values;
            return response.Headers.TryGetValues(name,out values) && values.Any(v=>v=="1" || String.Equals(v,"true",StringComparison.OrdinalIgnoreCase));
        }
        static string StatusError(int code)
        {
            switch (code) {
                case 401: case 403: return "Провайдер отклонил запрос. Проверь ключ, срок подписки и требования к HWID.";
                case 404: case 410: return "Подписка не найдена. Проверь ссылку в личном кабинете.";
                case 429: return "Провайдер ограничил частоту обновлений. Попробуй позже.";
                default: return "Провайдер вернул HTTP "+code+". Попробуй обновить подписку позже.";
            }
        }

        internal static bool IsSubscription(string input)
        {
            if (!input.StartsWith("https://",StringComparison.OrdinalIgnoreCase) || input.Contains("\n")) return false;
            Uri value;
            // An authenticated HTTPS proxy is a local server key, never a download URL.
            return !Uri.TryCreate(input,UriKind.Absolute,out value) || value.UserInfo.Length==0;
        }
        internal static async Task<VpnSubscription> Read(string input,string name,CancellationToken token,string hwid=null,string format=null,string preferred=null)
        {
            input=Unwrap(input); name=Clean(name ?? "");
            if (input.StartsWith("http://",StringComparison.OrdinalIgnoreCase) && !input.Contains("\n")) {
                Uri plain;
                if (!Uri.TryCreate(input,UriKind.Absolute,out plain) || plain.AbsolutePath!="/")
                    throw new InvalidDataException("Для подписки нужна защищённая ссылка HTTPS. Запроси её у провайдера.");
            }
            if (!IsSubscription(input))
                return await Task.Run(()=>Parse(input,name,null),token);
            Uri uri;
            if (!TryHttps(input,out uri)) throw new InvalidDataException("Проверь HTTPS-ссылку на подписку.");
            using (var handler=new HttpClientHandler { AllowAutoRedirect=false, UseCookies=false, AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate })
                return await Fetch(handler,uri,name,hwid,format,token,preferred).ConfigureAwait(false);
        }

        static string Agent(string format)
        {
            string app="ZapretDesktop/"+typeof(VpnImport).Assembly.GetName().Version.ToString(3);
            return (format=="links" ? "" : format=="clash" ? "ClashMeta/1.0 " : "sing-box/"+VpnCore.Version+" ")+app;
        }

        internal static async Task<VpnSubscription> Fetch(HttpMessageHandler handler,Uri origin,string name,string hwid,string format,CancellationToken token,string preferred=null)
        {
            try {
                Uri verified;
                if (origin==null || !TryHttps(origin.OriginalString,out verified))
                    throw new InvalidDataException("Проверь HTTPS-ссылку на подписку.");
                name=Clean(name ?? "");
                using (var client=new HttpClient(handler,false)) {
                    client.Timeout=TimeSpan.FromSeconds(24); client.MaxResponseContentBufferSize=Limit;
                    string requestFormat=format ?? (preferred=="links" ? "links" : "sing-box");
                    bool retried=false;
                    client.DefaultRequestHeaders.UserAgent.ParseAdd(Agent(requestFormat));
                    if (!String.IsNullOrEmpty(hwid)) {
                        if (!Regex.IsMatch(hwid,@"\A[a-zA-Z0-9=-]{10,64}\z")) throw new InvalidDataException("Не удалось подготовить идентификатор устройства.");
                        client.DefaultRequestHeaders.Add("x-hwid",hwid);
                        client.DefaultRequestHeaders.Add("x-device-os","Windows");
                        client.DefaultRequestHeaders.Add("x-ver-os",Environment.OSVersion.Version.ToString());
                        client.DefaultRequestHeaders.Add("x-device-model",Environment.Is64BitOperatingSystem ? "PC x64" : "PC");
                    }
                    var uri=origin;
                    for (int i=0;i<4;i++) {
                        using (var response=await client.GetAsync(uri,token).ConfigureAwait(false)) {
                            if (HeaderFlag(response,"x-hwid-max-devices-reached") || HeaderFlag(response,"x-hwid-limit"))
                                throw new InvalidDataException("Лимит устройств исчерпан. Освободи устройство в личном кабинете провайдера.");
                            if (HeaderFlag(response,"x-hwid-not-supported") || hwid==null && HeaderFlag(response,"x-hwid-active"))
                                throw new InvalidDataException("Провайдер требует идентификатор устройства. Разреши отправку HWID для этой подписки и повтори запрос.");
                            int code=(int)response.StatusCode;
                            if (code==301 || code==302 || code==303 || code==307 || code==308) {
                                Uri next;
                                if (response.Headers.Location==null || !Uri.TryCreate(uri,response.Headers.Location,out next) ||
                                    !TryHttps(next.AbsoluteUri,out next) || next.IdnHost!=origin.IdnHost || next.Port!=origin.Port)
                                    throw new InvalidDataException("Провайдер перенаправил запрос на другой адрес. Вставь прямую HTTPS-ссылку, чтобы не передать данные постороннему сайту.");
                                uri=next;
                                continue;
                            }
                            if (!response.IsSuccessStatusCode) throw new InvalidDataException(StatusError(code));
                            if (response.Content==null || response.Content.Headers.ContentLength==0)
                                throw new InvalidDataException("Провайдер прислал пустой список серверов.");
                            string body=await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                            token.ThrowIfCancellationRequested();
                            VpnSubscription sub;
                            try { sub=Parse(body,name,origin.OriginalString); }
                            catch (InvalidDataException) {
                                // Some panels return only usable keys to a generic client,
                                // or only JSON to sing-box. Never retry auth or HTTP errors.
                                string prefix=body.TrimStart();
                                if (retried || !String.IsNullOrEmpty(format) || i==3 || prefix.Length==0 || prefix.StartsWith("<") ||
                                    !(prefix.StartsWith("[") || prefix.StartsWith("{") || IsClash(prefix) || prefix.Contains("://"))) throw;
                                retried=true;
                                requestFormat=requestFormat=="links" ? "sing-box" : "links";
                                client.DefaultRequestHeaders.UserAgent.Clear();
                                client.DefaultRequestHeaders.UserAgent.ParseAdd(Agent(requestFormat));
                                continue;
                            }
                            sub.ResponseFormat=requestFormat;
                            IEnumerable<string> values;
                            foreach (string field in Fields)
                                if (response.Headers.TryGetValues(field,out values) || response.Content.Headers.TryGetValues(field,out values))
                                    Metadata(sub,field,values.FirstOrDefault());
                            sub.Alias=name;
                            if (name!="") sub.Name=name;
                            else if (sub.Name=="Мои серверы") {
                                var disposition=response.Content.Headers.ContentDisposition;
                                var file=disposition==null ? "" : (disposition.FileNameStar ?? disposition.FileName ?? "").Trim('"');
                                string label=Clean(Regex.Replace(file,@"\.(?:txt|yaml|yml|json|conf)$","",RegexOptions.IgnoreCase));
                                sub.Name=(label=="" || label.Length>60 || label.IndexOfAny(new[]{'/','\\',':','?'})>=0 || label==origin.Segments.Last()) ? origin.Host : label;
                            }
                            sub.SendHwid=!String.IsNullOrEmpty(hwid); sub.Format=format;
                            sub.HwidActive=HeaderFlag(response,"x-hwid-active");
                            return sub;
                        }
                    }
                    throw new InvalidDataException("Слишком много перенаправлений. Вставь прямую ссылку.");
                }
            } catch (InvalidDataException) { token.ThrowIfCancellationRequested(); throw; }
            catch (OperationCanceledException) { token.ThrowIfCancellationRequested(); throw new InvalidDataException("Провайдер не ответил вовремя. Повтори попытку позже."); }
            catch { token.ThrowIfCancellationRequested(); throw new InvalidDataException("Не удалось загрузить подписку. Проверь сеть, HTTPS-ссылку и формат ответа."); }
        }
    }
}
