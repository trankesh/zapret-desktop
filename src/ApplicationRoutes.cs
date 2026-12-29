using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ZapretDesktop
{
    // One rule per executable name. winws2 strips the path, so using full paths
    // for the VPN half would give the same rule two different meanings.
    internal sealed class ApplicationRoutes
    {
        internal const string RulesFile="routes-apps.tsv";
        internal const string SkipFile="processes-direct.txt";
        internal const string IncludeFile="processes-zapret.txt";
        readonly string file,skip,include;
        readonly string original,oldSkip,oldInclude;
        readonly Dictionary<string,RouteMode> saved=new Dictionary<string,RouteMode>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string,RouteMode> rules;
        internal IEnumerable<string> Names { get { return rules.Keys.OrderBy(n=>n,StringComparer.OrdinalIgnoreCase); } }
        internal int Count { get { return rules.Count; } }
        internal bool Has(RouteMode mode) { return rules.ContainsValue(mode); }
        internal bool Dirty { get { return rules.Count!=saved.Count || saved.Any(p=>Mode(p.Key)!=p.Value); } }
        internal RouteMode Mode(string name)
        {
            RouteMode mode;
            return name!=null && rules.TryGetValue(name,out mode) ? mode : RouteMode.Default;
        }

        internal static string Name(string input)
        {
            if (String.IsNullOrWhiteSpace(input) || input.IndexOfAny(Path.GetInvalidFileNameChars())>=0) return null;
            string name=input.Trim();
            if (!name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)) return null;
            string stem=name.Substring(0,name.Length-4);
            if (String.IsNullOrWhiteSpace(stem) || stem=="." || stem==".." || name.StartsWith("#") ||
                name.Length>255 || Encoding.UTF8.GetByteCount(name)>900 || name.Any(Char.IsControl) ||
                name.Any(c=>Char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format)) return null;
            return stem+".exe";
        }
        internal void Set(string input,RouteMode mode)
        {
            string name=Name(input);
            if (name==null || !Enum.IsDefined(typeof(RouteMode),mode))
                throw new InvalidDataException("Укажи имя файла с расширением .exe, например firefox.exe.");
            if (mode==RouteMode.Default) rules.Remove(name);
            else rules[name]=mode;
        }

        static string Read(string path) { return File.Exists(path) ? File.ReadAllText(path) : null; }
        internal ApplicationRoutes(string root)
        {
            string dir=Path.Combine(root,"lists");
            file=Path.Combine(dir,RulesFile); skip=Path.Combine(dir,SkipFile); include=Path.Combine(dir,IncludeFile);
            original=Read(file); oldInclude=Read(include); oldSkip=Read(skip);
            foreach (string row in (original ?? "").Split(new[]{'\n','\r'},StringSplitOptions.RemoveEmptyEntries)) {
                string[] cells=row.Split('\t');
                RouteMode mode;
                string name=Name(cells[0]);
                if (cells.Length!=2 || name==null || name!=cells[0] || saved.ContainsKey(name) ||
                    !Enum.TryParse(cells[1],out mode) || mode==RouteMode.Default || !Enum.IsDefined(typeof(RouteMode),mode) || cells[1]!=mode.ToString())
                    throw new InvalidDataException("Не удалось прочитать правила приложений в "+RulesFile+". Проверь имена EXE и маршруты.");
                saved.Add(name,mode);
            }
            rules=new Dictionary<string,RouteMode>(saved,StringComparer.OrdinalIgnoreCase);
        }

        internal void CheckUnchanged()
        {
            if (Read(file)!=original || Read(skip)!=oldSkip || Read(include)!=oldInclude)
                throw new IOException("Правила приложений были изменены. Открой маршруты заново.");
        }
        string ListFor(bool zapret)
        {
            return String.Concat(Names.Where(n=>(Mode(n)==RouteMode.Zapret)==zapret).Select(n=>n+"\r\n"));
        }
        internal void Write(bool sync,Action<string,string,string> write)
        {
            if (!Dirty && !(sync && (original!=null || oldInclude!=null || oldSkip!=null))) return;
            write(include,oldInclude,ListFor(true));
            write(skip,oldSkip,ListFor(false));
            if (Dirty) write(file,original,String.Concat(Names.Select(n=>n+"\t"+Mode(n)+"\r\n")));
        }
        internal void RequireLists()
        {
            if (Count==0) return;
            if (oldSkip!=ListFor(false) || oldInclude!=ListFor(true))
                throw new InvalidOperationException("Списки приложений изменились. Открой маршруты заново перед запуском.");
        }

        // sing-box accepts RE2. Anchor the basename, ignore Windows casing and
        // escape symbols literally, even if an EXE contains brackets or dots.
        internal static string ProcessPattern(string name)
        {
            if (Name(name)==null) throw new InvalidDataException("Неверное имя процесса.");
            var pattern=new StringBuilder(@"(?i)(?:^|[\\/])");
            foreach (char c in name) {
                if (@"\.+*?()|[]{}^$".IndexOf(c)>=0) pattern.Append('\\');
                pattern.Append(c);
            }
            return pattern.Append('$').ToString();
        }
        internal void ApplyVpn(List<object> traffic,List<object> dns,bool split=false)
        {
            foreach (var group in Names.GroupBy(n=>Mode(n)==RouteMode.Vpn ? "vpn" :
                         !split ? "direct" : Mode(n)==RouteMode.Zapret ? VpnApplicationRelay.StrategyTag : VpnApplicationRelay.DirectTag)
                         .OrderBy(g=>g.Key=="vpn" ? 0 : 1)) {
                var patterns=group.Select(ProcessPattern).ToArray();
                traffic.Add(new { process_path_regex=patterns,action="route",outbound=group.Key });
                dns.Add(new { process_path_regex=patterns,action="route",server=group.Key=="vpn" ? "remote" : "base" });
            }
        }
    }
}
