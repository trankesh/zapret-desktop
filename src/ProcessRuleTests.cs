using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace ZapretDesktop
{
    internal static partial class FeatureTests
    {
        static void ProcessRuleTests(string root,IEnumerable<Strategy> strategies)
        {
            // No installed apps, paths, prompts or active processes are required.
            string fixture=Path.Combine(root,"app-fixture");
            Directory.CreateDirectory(Path.Combine(fixture,"app-2.0.0"));
            string executable=Path.Combine(fixture,"app-2.0.0","Music Player.exe");
            File.WriteAllText(executable,"fixture");
            string manifest=Path.Combine(fixture,"AppxManifest.xml");
            File.WriteAllText(manifest,@"<Package><Applications>
                <Application Id=""Test"" Executable=""app-2.0.0\Music Player.exe""/>
                <Application Id=""Wrong"" Executable=""..\wrong.exe""/>
                <Application Id=""UNC"" Executable=""\\example.invalid\test.exe""/>
                </Applications></Package>");
            Check(WindowsApps.ManifestTarget(fixture,"test")==executable && WindowsApps.ManifestTarget(fixture,"Unknown")==null &&
                WindowsApps.ManifestTarget(fixture,"Wrong")==null && WindowsApps.ManifestTarget(fixture,"UNC")==null,
                "match the correct packaged app, only inside the package");
            var launcher=new WindowsApp("Update.exe","Player",Path.Combine(fixture,"Update.exe"));
            var appInfo=WindowsApps.ResolveShortcut(launcher,"--processStart \"Music Player.exe\" --process-start-args test");
            Check(appInfo!=null && appInfo.FileName==executable && appInfo.Name=="Music Player.exe" && appInfo.Title=="Player" &&
                WindowsApps.ResolveShortcut(launcher,"--processStart ..\\escape.exe")==null &&
                WindowsApps.ResolveShortcut(launcher,"--processStart missing.exe")==null &&
                WindowsApps.ResolveShortcut(launcher,"")==null,"shortcuts resolve only existing application names");
            Check(WindowsApps.FromPath(@"\\example.invalid\app.exe","Forbidden")==null &&
                WindowsApps.FromPath(manifest,"Not executable")==null && WindowsApps.FromPath(executable,"Music")!=null,
                "picker only accepts local EXEs");
            var draft=new DomainRoutes(root);
            var app=draft.Apps;
            var flowseal=Bundle.EnginePath(root);
            var original=File.ReadAllBytes(flowseal);
            var strategy=strategies.First();
            var plain=Bundle.Arguments(strategy,root,new GameFilter());
            Check(!draft.Dirty && app.Count==0 && !ProcessEngine.UsesRules(plain),"app rules are opt-in");
            foreach(string bad in new[]{null,"","*","cmd","foo.txt","*.exe","a?.exe","a.exe --filter-app","a\nb.exe",
                ".exe","#test.exe","C:\\temp\\tool.exe","..\\x.exe","a\tb.exe",@"x"" --new.exe"})
                Check(ApplicationRoutes.Name(bad)==null,"invalid application name");
            app.Set("Game [1]+.exe",RouteMode.Vpn);
            string pattern=ApplicationRoutes.ProcessPattern("Game [1]+.exe");
            Check(Regex.IsMatch(@"C:\games\GAME [1]+.EXE",pattern) && Regex.IsMatch("game [1]+.exe",pattern) &&
                !Regex.IsMatch(@"C:\games\notgame [1]+.exe",pattern) && !Regex.IsMatch("game 1.exe",pattern),"exact Windows image pattern");
            Check(draft.HasVpn && draft.Dirty && !draft.Configured.Any(d=>draft.Mode(d)==RouteMode.Vpn),
                "apps without VPN domains count as a VPN route");
            app.Set("game [1]+.EXE",RouteMode.Default);
            Check(!draft.Dirty && !draft.HasVpn,"undo removes pending application route");
            app.Set("Browser.exe",RouteMode.Vpn);
            app.Set("игра с пробелами.exe",RouteMode.Zapret);
            app.Set("Music,Player.exe",RouteMode.Exclude);
            draft.Save();
            draft=new DomainRoutes(root);
            Check(draft.Apps.Mode("browser.exe")==RouteMode.Vpn && draft.Apps.Count==3 && !draft.Dirty,"app routes roundtrip");
            draft.Apps.Set("BROWSER.EXE",RouteMode.Exclude); draft.Apps.Set("browser.exe",RouteMode.Vpn);
            Check(!draft.Dirty && draft.Apps.Count==3,"case insensitive change and restore");
            string dir=Path.Combine(root,"lists");
            var rules=Path.Combine(dir,ApplicationRoutes.RulesFile);
            var skip=Path.Combine(dir,ApplicationRoutes.SkipFile);
            var allow=Path.Combine(dir,ApplicationRoutes.IncludeFile);
            Check(File.ReadAllLines(skip).SequenceEqual(new[]{"Browser.exe","Music,Player.exe"}) &&
                File.ReadAllLines(allow).Single()=="игра с пробелами.exe","split application lists, UTF8, spaces and punctuation");
            var packetEdit=new StrategyDraft(strategy,root);
            Check(!packetEdit.Dirty && !packetEdit.HasReplacements,"no staged changes on open");
            string packet=packetEdit.Slots.First();
            packetEdit.Set(packet,"stun.bin");
            Check(packetEdit.Dirty && packetEdit.Changed(packet),"mark a staged change");
            packetEdit.Undo();
            Check(!packetEdit.Dirty && !packetEdit.Changed(packet),"cancel packet edits");
            packetEdit.Set(packet,"stun2.bin");packetEdit.Save();
            Check(!packetEdit.Dirty && packetEdit.HasReplacements && packetEdit.Replacement(packet)=="stun2.bin",
                "saved edits are now the baseline");
            packetEdit.Set(packet,packetEdit.Original(packet));
            Check(packetEdit.Changed(packet) && packetEdit.Replacement(packet)==null,"selecting the original slot removes its override");
            packetEdit.Undo();
            Check(packetEdit.HasReplacements && !packetEdit.Dirty,"undo restores committed state");
            packetEdit.Reset();packetEdit.Save();
            Check(!packetEdit.Dirty && !packetEdit.HasReplacements && !new StrategyDraft(strategy,root).HasReplacements,
                "whole-strategy reset persists");
            var savedFakes=StrategyFakes.Read(strategy,root);
            var alternatives=new Dictionary<string,string> { {"ACTIVE_GAME","stun2.bin"},{"ACTIVE_DISCORD","stun.bin"} };
            StrategyFakes.SaveChanges(strategy,root,savedFakes,alternatives);
            string combined=Bundle.Arguments(strategy,root,new GameFilter());
            Check(combined.StartsWith("--chdir ") && ProcessEngine.UsesRules(combined) &&
                combined.Contains("--blob=zapret_gui_override_ACTIVE_GAME:@") && combined.Contains(":blob=zapret_gui_override_ACTIVE_DISCORD:"),
                "application routes and multiple strategy overrides can be combined");
            Throws(()=>StrategyFakes.SaveChanges(strategy,root,savedFakes,alternatives),"stale strategy packet edit rejected");
            Throws(()=>StrategyFakes.SaveChanges(strategy,root,alternatives,new Dictionary<string,string> {
                {"ACTIVE_GAME",null},{"ACTIVE_DISCORD","missing.bin"} }),"invalid replacement rejected as a unit");
            Check(Bundle.Arguments(strategy,root,new GameFilter())==combined,"batch edit failure did not change packets");
            StrategyFakes.SaveChanges(strategy,root,alternatives,alternatives.Keys.ToDictionary(k=>k,k=>(string)null));
            Check(StrategyFakes.Read(strategy,root).Count==0 && !Bundle.Arguments(strategy,root,new GameFilter()).Contains("zapret_gui_override_"),
                "restore all strategy defaults without touching process rules");
            string cmd=null;
            foreach (var mode in Flowseal2.YoutubeModes) {
                Flowseal2.SaveYoutubeMode(root,mode);
                foreach(var current in strategies) {
                    var game=new GameFilter {Mode="all"};
                    cmd=Bundle.Arguments(current,root,game);
                    string[] argv=SelfTest.Split(cmd);
                    Check(argv.All(a=>a.StartsWith("--")) && argv.Contains("--applist=gui_direct:@"+skip) &&
                        argv.Contains("--applist=gui_zapret:@"+allow) && argv[0]=="--chdir","app list quoting "+current.Name);
                    var paired=SelfTest.Split(ProcessEngine.WithTunnel(cmd));
                    Check(paired[0]=="--chdir" && paired[1]=="--wf-raw-filter="+ProcessEngine.TunnelFilter &&
                        paired.Contains("--applist=gui_transport:"+VpnApplicationRelay.DirectFile+","+VpnCore.XrayFile) &&
                        paired.Contains("--applist=gui_zapret:"+VpnApplicationRelay.StrategyFile) &&
                        paired.Contains("--applist=gui_zapret:@"+allow) &&
                        Array.IndexOf(paired,"--filter-applist=gui_transport")<Array.IndexOf(paired,"--new"),
                        "TUN ownership preserved for "+current.Name+" "+mode);
                    var profiles=Regex.Split(cmd,@"\s+--new(?=\s|$)");
                    var special=profiles.Where(s=>s.Contains("--filter-applist=gui_zapret")).ToArray();
                    Check(profiles[0].Contains("--filter-applist=gui_direct") && !profiles[0].Contains("--lua-desync") &&
                        special.Length==2 && special.All(s=>!s.Contains("--hostlist") && !s.Contains("--import=h") && s.Contains("--lua-desync=")) &&
                        special.Any(s=>s.Contains("--filter-tcp=")) && special.Any(s=>s.Contains("--filter-udp=") || s.Contains("--filter-l7=quic")),
                        "scoped general profiles for "+current.Name+" "+mode);
                }
            }
            Flowseal2.SaveYoutubeMode(root,"ws-disorder");
            string side=ProcessEngine.ForLaunch(root,strategy,cmd);
            Check(Path.GetFileName(side)==ProcessEngine.FileName && File.ReadAllBytes(flowseal).SequenceEqual(original),"stock core untouched");
            Check(ProcessEngine.ForLaunch(root,strategy,cmd)==side,"verified side by side core reused");
            File.AppendAllText(side,"!");
            Throws(()=>ProcessEngine.ForLaunch(root,strategy,cmd),"tampered app core rejected");
            File.Delete(side);
            var other=new DomainRoutes(root);
            draft.Apps.Set("игра с пробелами.exe",RouteMode.Default);
            draft.Save();
            Check(!Bundle.Arguments(strategy,root,new GameFilter()).Contains("--applist=gui_zapret:"),"pass through only");
            other.Apps.Set("New.exe",RouteMode.Vpn);
            Throws(()=>other.Save(),"stale application edit rejected");
            draft=new DomainRoutes(root);
            foreach(string name in draft.Apps.Names.ToArray()) draft.Apps.Set(name,RouteMode.Default);
            draft.Save();
            Check(ProcessEngine.WithTunnel(plain)==plain && Bundle.Arguments(strategy,root,new GameFilter())==plain && ProcessEngine.ForLaunch(root,strategy,plain)==flowseal,
                "no extra switches or executable when process rules are removed");
            File.WriteAllText(rules,"a.exe\tVpn\nA.exe\tZapret\n");
            Throws(()=>new DomainRoutes(root),"reject duplicate process names");
            File.Delete(rules); File.Delete(skip); File.Delete(allow);
        }
    }
}
