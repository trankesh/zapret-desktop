using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ZapretDesktop
{
    internal static class ProcessEngine
    {
        internal const string Version="1.0.9";
        internal const string FileName="winws2-gui-"+Version+".exe";
        const string FlowsealHash="9F25492575FF7C3F9E0D6211DAAC85704C309A0CA695423F0276D9EBDE3156AA";
        const string NativeHash="9F03A077DDF22CC5704176BD5C2BCBF54246F83BF3F04D001301F91E2408ED2D";
        const string UpdateHint="Для правил приложений в Zapret нужен winws2 с поддержкой applist. Выбери встроенный Flowseal 2.0.0 или обнови свой набор.";
        const string Skip="gui_direct";
        const string Include="gui_zapret";
        static readonly Regex Boundary=new Regex(@"\s+--new(?=\s|$)",RegexOptions.CultureInvariant);
        static readonly Regex Hosts=new Regex(@"(?<!\S)--hostlist(?:-domains|-exclude|-exclude-domains)?=(?:""[^""]*""|[^\s]+)",RegexOptions.CultureInvariant);
        static readonly Regex NameOption=new Regex(@"(?<!\S)--name=(?:""[^""]*""|[^\s]+)",RegexOptions.CultureInvariant);

        // These are normal Flowseal profiles. Add a process-only fallback after each
        // general domain profile, keeping its transport, payload and Lua parameters.
        internal static string Apply(string root,string arguments)
        {
            string lists=Path.GetFullPath(Path.Combine(root,"lists"));
            if (!File.Exists(Path.Combine(lists,ApplicationRoutes.RulesFile))) return arguments;
            var apps=new ApplicationRoutes(root);
            if (apps.Count==0) return arguments;
            if (!arguments.StartsWith("--chdir ",StringComparison.Ordinal) || !Bundle.IsV2(root))
                throw new InvalidOperationException(UpdateHint);
            if (Regex.IsMatch(arguments,@"(?<!\S)--(?:ctrack-disable|applist|filter-applist(?:-neg)?|filter-app-status)(?:=|\s|$)"))
                throw new InvalidOperationException("В стратегии уже настроены процессы или отключено отслеживание соединений. Выбери другую стратегию.");
            apps.RequireLists();
            bool include=apps.Has(RouteMode.Zapret);
            bool skip=apps.Has(RouteMode.Vpn) || apps.Has(RouteMode.Exclude);
            string args=arguments.Substring("--chdir ".Length);
            var prefix=new StringBuilder("--chdir ");
            if (include) prefix.Append("--applist="+Include+":@"+Engine.Quote(Path.Combine(lists,ApplicationRoutes.IncludeFile))+" ");
            if (skip) {
                prefix.Append("--applist="+Skip+":@"+Engine.Quote(Path.Combine(lists,ApplicationRoutes.SkipFile))+" ");
                // The first matching profile is empty. Exempted applications also
                // skip specialised UDP, YouTube, IP and Game Filter profiles.
                prefix.Append("--name=GUI-Direct --filter-applist="+Skip+" --new ");
            }
            if (include) {
                string anchor="--hostlist="+Engine.Quote(Path.Combine(lists,"list-general-user.txt"));
                bool ipTemplate=Regex.IsMatch(args,@"(?<!\S)--template=i(?=\s|$)");
                var result=new List<string>();
                int count=0;
                foreach (string profile in Boundary.Split(args)) {
                    result.Add(profile);
                    if (profile.IndexOf(anchor,StringComparison.OrdinalIgnoreCase)<0 ||
                        profile.Contains("--template=") || !profile.Contains("--lua-desync=")) continue;
                    if (Regex.IsMatch(profile,@"(?<!\S)--(?:wf-|lua-init=|blob=|hostlist-auto)"))
                        throw new InvalidOperationException("Стратегия не разделяет общие параметры и правила сайтов. Выбери стратегию Flowseal 2.");
                    string fallback=NameOption.Replace(Hosts.Replace(profile,""),"");
                    // h contains domain exceptions. When an app overrides a site,
                    // retain Flowseal's IP exclusions (i), not its domain list.
                    if (ipTemplate) fallback=Regex.Replace(fallback,@"(?<!\S)--import=h(?=\s|$)","--import=i");
                    fallback=Regex.Replace(fallback,@"(?<!\S)--import=i(?:\s+--import=i)+(?=\s|$)","--import=i");
                    result.Add("--name=GUI-App-"+(++count)+" --filter-applist="+Include+" "+fallback.Trim());
                }
                if (count==0) throw new InvalidOperationException("У стратегии нет общего профиля для приложений. Выбери стратегию из Flowseal 2.");
                args=String.Join(" --new ",result);
            }
            string compiled=prefix.ToString()+args;
            if (compiled.Length>31800) throw new InvalidOperationException("Слишком длинная команда Zapret. Помести набор в папку с коротким путём.");
            return compiled;
        }

        // In combined mode TUN owns the first leg. Only filter the final
        // physical socket. The selector hands direct and strategy traffic to
        // different verified workers so their identities survive the handoff.
        internal const string TunnelFilter="((ip and ip.SrcAddr != 172.28.97.1 and ip.DstAddr != 172.28.97.1) or "+
            "(ipv6 and ipv6.SrcAddr != fd17:91:21::1 and ipv6.DstAddr != fd17:91:21::1))";
        internal static string WithTunnel(string args)
        {
            if (!UsesRules(args)) return args;
            if (!args.StartsWith("--chdir ",StringComparison.Ordinal) ||
                Regex.IsMatch(args,@"(?<!\S)--wf-raw(?:-filter)?(?:=|\s|$)"))
                throw new InvalidOperationException("Стратегия задаёт свой фильтр сетевого интерфейса. Для правил приложений в режиме «Вместе» выбери стратегию Flowseal 2.");
            var prefix=new StringBuilder("--chdir --wf-raw-filter="+Engine.Quote(TunnelFilter)+" ");
            prefix.Append("--applist=gui_transport:"+VpnApplicationRelay.DirectFile+","+VpnCore.XrayFile+" ");
            if (args.Contains("--applist="+Include+":@"))
                prefix.Append("--applist="+Include+":"+VpnApplicationRelay.StrategyFile+" ");
            prefix.Append("--name=GUI-Transport --filter-applist=gui_transport --new ");
            string combined=prefix+args.Substring("--chdir ".Length);
            if (combined.Length>31800) throw new InvalidOperationException("Слишком длинная команда Zapret. Помести набор в папку с коротким путём.");
            return combined;
        }

        static string Hash(Stream stream)
        {
            using (var algorithm=SHA256.Create()) return BitConverter.ToString(algorithm.ComputeHash(stream)).Replace("-","");
        }
        static string Digest(string path)
        {
            using (var stream=File.OpenRead(path)) return Hash(stream);
        }
        static bool NeedsBundledCore(string native)
        {
            if (!Path.GetFileName(native).Equals("winws2.exe",StringComparison.OrdinalIgnoreCase) || !File.Exists(native))
                throw new InvalidOperationException(UpdateHint);
            string hash=Digest(native);
            if (hash==NativeHash) return false;
            if (hash==FlowsealHash) return true;
            // Do not execute an unfamiliar binary to discover supported switches.
            if (new FileInfo(native).Length<16777216) {
                string help=Encoding.ASCII.GetString(File.ReadAllBytes(native));
                if (help.Contains("--applist=") && help.Contains("--filter-applist=")) return false;
            }
            throw new InvalidOperationException(UpdateHint);
        }
        internal static string Compatibility(string root)
        {
            try { NeedsBundledCore(Bundle.EnginePath(root)); return null; }
            catch (InvalidOperationException) { return UpdateHint; }
            catch (IOException) { return "Не удалось проверить ядро Zapret."; }
            catch (UnauthorizedAccessException) { return "Нет доступа к ядру Zapret."; }
        }
        internal static bool UsesRules(string args)
        {
            return args!=null && args.IndexOf("--applist=gui_",StringComparison.Ordinal)>=0;
        }

        internal static string ForLaunch(string root,Strategy strategy,string args)
        {
            string normal=Bundle.EnginePath(root,strategy);
            if (!UsesRules(args) || !NeedsBundledCore(normal)) return normal;
            var path=Path.Combine(root,"bin",FileName);
            if (!File.Exists(path)) {
                string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
                try {
                    using (var archive=Assembly.GetExecutingAssembly().GetManifestResourceStream("Routes.winws2.zip"))
                    using (var zip=new ZipArchive(archive,ZipArchiveMode.Read))
                    using (var source=zip.GetEntry("winws2.exe").Open())
                    using (var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                        source.CopyTo(output);
                    if (Digest(temp)!=NativeHash) throw new InvalidDataException("Проверка встроенного winws2 не пройдена.");
                    File.Move(temp,path);
                } finally { if (File.Exists(temp)) File.Delete(temp); }
            }
            Verify(path);
            return path;
        }
        internal static void Verify(string file)
        {
            if (Digest(file)!=NativeHash)
                throw new InvalidDataException("Проверка "+FileName+" не пройдена. Удали этот файл из папки bin, чтобы восстановить его при запуске.");
        }
    }
}
