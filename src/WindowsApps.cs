using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Xml;

namespace ZapretDesktop
{
    // Path and title are UI metadata only. Only the executable basename is saved.
    internal sealed class WindowsApp
    {
        internal readonly string Name,Title,FileName,Package;
        internal WindowsApp(string name,string title,string path=null,string package=null)
        {
            Name=name;
            Title=String.IsNullOrWhiteSpace(title) ? name : title.Trim();
            FileName=path; Package=package;
        }
    }

    internal static class WindowsApps
    {
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
        static extern int GetPackagesByPackageFamily(string family,ref uint count,[Out] IntPtr[] names,ref uint length,IntPtr buffer);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
        static extern int GetPackagePathByFullName(string fullName,ref uint length,StringBuilder path);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern IntPtr OpenProcess(int access,bool inherit,int id);
        [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode)]
        static extern bool QueryFullProcessImageName(IntPtr process,uint flags,StringBuilder name,ref int length);
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr handle);
        [DllImport("shell32.dll",CharSet=CharSet.Unicode)]
        static extern uint ExtractIconEx(string file,int index,out IntPtr large,IntPtr small,uint count);
        [DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr icon);

        [StructLayout(LayoutKind.Sequential)]
        struct IconSize { internal int Width,Height; }
        [ComImport,Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IImageFactory
        {
            [PreserveSig] int GetImage(IconSize size,uint flags,out IntPtr bitmap);
        }
        [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int SHCreateItemFromParsingName(string path,IntPtr context,ref Guid iid,out IImageFactory item);
        [DllImport("gdi32.dll")]
        static extern bool DeleteObject(IntPtr bitmap);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int GetApplicationUserModelId(IntPtr handle,ref uint length,StringBuilder id);
        static readonly Regex PackageId=new Regex(@"\A[A-Za-z0-9._-]{3,180}![a-zA-Z0-9._-]{1,80}\z");

        static bool Local(string path)
        {
            try {
                if (String.IsNullOrWhiteSpace(path) || path.Length<4 || !Char.IsLetter(path[0]) || path[1]!=':' || path[2]!='\\' ||
                    path.IndexOf(':',2)>=0 || path.IndexOf('\0')>=0) return false;
                var kind=new DriveInfo(path.Substring(0,3)).DriveType;
                return kind==DriveType.Fixed || kind==DriveType.Removable || kind==DriveType.Ram;
            } catch { return false; }
        }
        internal static WindowsApp FromPath(string path,string title)
        {
            if (!Local(path)) return null;
            string name=ApplicationRoutes.Name(Path.GetFileName(path));
            if (name==null || !File.Exists(path)) return null;
            return new WindowsApp(name,title,path);
        }
        internal static BitmapSource ReadIcon(string path)
        {
            if (!Local(path) || !path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)) return null;
            IntPtr icon=IntPtr.Zero;
            try {
                uint count=ExtractIconEx(path,0,out icon,IntPtr.Zero,1);
                if (count!=1 || icon==IntPtr.Zero) return null;
                var result=Imaging.CreateBitmapSourceFromHIcon(icon,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
                result.Freeze();
                return result;
            } catch { return null; }
            finally { if (icon!=IntPtr.Zero) DestroyIcon(icon); }
        }
        // Some Store applications have no icon in the executable. Ask Windows
        // for the icon of the registered AppsFolder item, never a thumbnail.
        internal static BitmapSource IconFor(WindowsApp app)
        {
            if (app.Package!=null && PackageId.IsMatch(app.Package)) {
                IImageFactory factory=null;
                IntPtr handle=IntPtr.Zero;
                try {
                    var iid=typeof(IImageFactory).GUID;
                    if (SHCreateItemFromParsingName(@"shell:AppsFolder\"+app.Package,IntPtr.Zero,ref iid,out factory)>=0 &&
                        factory.GetImage(new IconSize { Width=48,Height=48 },4,out handle)>=0 && handle!=IntPtr.Zero) {
                        var result=Imaging.CreateBitmapSourceFromHBitmap(handle,IntPtr.Zero,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
                        result.Freeze();
                        return result;
                    }
                } catch { /* Older shell versions may only support EXE icons. */ }
                finally {
                    if (handle!=IntPtr.Zero) DeleteObject(handle);
                    Release(factory);
                }
            }
            return ReadIcon(app.FileName);
        }
        static string ProcessPath(int id,out string package)
        {
            package=null;
            IntPtr handle=OpenProcess(0x1000,false,id); // PROCESS_QUERY_LIMITED_INFORMATION
            if (handle==IntPtr.Zero) return null;
            try {
                uint len=256;
                var identity=new StringBuilder((int)len);
                if (GetApplicationUserModelId(handle,ref len,identity)==0 && PackageId.IsMatch(identity.ToString()))
                    package=identity.ToString();
                int n=2048;
                var path=new StringBuilder(n);
                return QueryFullProcessImageName(handle,0,path,ref n) ? path.ToString() : null;
            } finally { CloseHandle(handle); }
        }
        static string ProcessTitle(string path,string name)
        {
            if (path==null) return name;
            try {
                string description=FileVersionInfo.GetVersionInfo(path).FileDescription;
                if (!String.IsNullOrWhiteSpace(description) && description.Length<=128 &&
                    !description.Any(Char.IsControl) && description.IndexOfAny(new[]{'\\','/'})<0)
                    return description.Trim();
            } catch (IOException) {} catch (UnauthorizedAccessException) {}
            catch (System.ComponentModel.Win32Exception) {} catch (ArgumentException) {}
            return name;
        }
        internal static WindowsApp[] Running()
        {
            var names=new Dictionary<string,WindowsApp>(StringComparer.OrdinalIgnoreCase);
            int session,id;
            using (var self=Process.GetCurrentProcess()) { session=self.SessionId; id=self.Id; }
            foreach (var process in Process.GetProcesses()) using (process) {
                try {
                    if (process.Id==id || process.SessionId!=session) continue;
                    string package;
                    string path=ProcessPath(process.Id,out package);
                    string name=ApplicationRoutes.Name(path==null ? process.ProcessName+".exe" : Path.GetFileName(path));
                    if (name==null || names.ContainsKey(name)) continue;
                    if (!Local(path)) path=null;
                    // The client owns these workers. Their exact paths are already
                    // exempt from application routing to avoid recursive tunnels.
                    if (path!=null && String.Equals(Path.GetDirectoryName(path),Path.Combine(ApplicationPaths.DataDirectory,"vpn"),StringComparison.OrdinalIgnoreCase))
                        continue;
                    names.Add(name,new WindowsApp(name,ProcessTitle(path,name),path,package));
                } catch (InvalidOperationException) {}
                  catch (NotSupportedException) {}
                  catch (System.ComponentModel.Win32Exception) {}
                  catch (ArgumentException) {}
            }
            return names.Values.OrderBy(n=>n.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
        }

        // Resolve an AppUserModelID through registered package manifests. Never
        // use a package's display name, an AUMID or a shortcut argument as an EXE.
        internal static string ManifestTarget(string root,string id)
        {
            if (!Local(root) || String.IsNullOrWhiteSpace(id)) return null;
            var options=new XmlReaderSettings {DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=4194304};
            using (var reader=XmlReader.Create(Path.Combine(root,"AppxManifest.xml"),options)) {
                while (reader.Read()) {
                    if (reader.NodeType!=XmlNodeType.Element || reader.LocalName!="Application" ||
                        !String.Equals(reader.GetAttribute("Id"),id,StringComparison.OrdinalIgnoreCase)) continue;
                    string file=reader.GetAttribute("Executable");
                    if (String.IsNullOrEmpty(file) || Path.IsPathRooted(file)) return null;
                    string prefix=Path.GetFullPath(root).TrimEnd('\\')+"\\";
                    string target=Path.GetFullPath(Path.Combine(prefix,file));
                    if (!target.StartsWith(prefix,StringComparison.OrdinalIgnoreCase) || !Local(target)) return null;
                    return target;
                }
            }
            return null;
        }
        static string Packaged(string appId)
        {
            if (String.IsNullOrEmpty(appId) || !PackageId.IsMatch(appId)) return null;
            int split=appId.IndexOf('!');
            if (split<=0 || split>=appId.Length-1) return null;
            string family=appId.Substring(0,split),id=appId.Substring(split+1);
            uint count=0,length=0;
            if (GetPackagesByPackageFamily(family,ref count,null,ref length,IntPtr.Zero)!=122 ||
                count==0 || count>1024 || length==0 || length>2097152) return null;
            var names=new IntPtr[count];
            var buffer=Marshal.AllocHGlobal((int)length*2);
            try {
                if (GetPackagesByPackageFamily(family,ref count,names,ref length,buffer)!=0) return null;
                for (int i=0;i<count;i++) {
                    if (names[i]==IntPtr.Zero) continue;
                    uint capacity=1024;
                    var path=new StringBuilder((int)capacity);
                    if (GetPackagePathByFullName(Marshal.PtrToStringUni(names[i]),ref capacity,path)!=0) continue;
                    try {
                        var target=ManifestTarget(path.ToString(),id);
                        if (!String.IsNullOrEmpty(target) && File.Exists(target)) return target;
                    } catch (IOException) {} catch (UnauthorizedAccessException) {} catch (XmlException) {}
                }
            } finally { Marshal.FreeHGlobal(buffer); }
            return null;
        }
        static void Release(object value)
        {
            if (value!=null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
        }
        static string Property(dynamic item,string key)
        {
            try { return Convert.ToString(item.ExtendedProperty(key)); }
            catch { return ""; }
        }
        // Squirrel shortcuts point at a shared Update.exe. That updater only
        // starts the real program. Never route every copy of it by mistake.
        internal static WindowsApp ResolveShortcut(WindowsApp launcher,string arguments)
        {
            if (launcher==null || !launcher.Name.Equals("Update.exe",StringComparison.OrdinalIgnoreCase)) return launcher;
            var target=Regex.Match(arguments ?? "",@"(?:^|\s)--processStart(?:=|\s+)(?:""([^""]+\.exe)""|(\S+\.exe))(?=\s|$)",RegexOptions.IgnoreCase);
            if (!target.Success) return null;
            string name=ApplicationRoutes.Name(target.Groups[1].Success ? target.Groups[1].Value : target.Groups[2].Value);
            if (name==null || name.Equals(launcher.Name,StringComparison.OrdinalIgnoreCase)) return null;
            string root=Path.GetDirectoryName(launcher.FileName);
            foreach (var dir in Directory.EnumerateDirectories(root,"app-*").Take(120)
                         .Where(d=>(File.GetAttributes(d)&FileAttributes.ReparsePoint)==0).OrderByDescending(Directory.GetLastWriteTimeUtc)) {
                var app=FromPath(Path.Combine(dir,name),launcher.Title);
                if (app!=null) return app;
            }
            return FromPath(Path.Combine(root,name),launcher.Title);
        }
        static WindowsApp[] Catalog()
        {
            var apps=new Dictionary<string,WindowsApp>(StringComparer.OrdinalIgnoreCase);
            dynamic shell=null,folder=null,items=null;
            try {
                shell=Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application",true));
                folder=shell.NameSpace("shell:AppsFolder");
                if (folder==null) return new WindowsApp[0];
                items=folder.Items();
                int count=items.Count;
                for (int i=0;i<count;i++) {
                    dynamic item=null;
                    try {
                        item=items.Item(i);
                        if (item==null) continue;
                        string title=Convert.ToString(item.Name);
                        string path=Property(item,"System.Link.TargetParsingPath");
                        var app=FromPath(path,title);
                        if (app==null) {
                            string raw=Convert.ToString(item.Path);
                            app=FromPath(raw,title);
                            if (app==null) {
                                string identity=Property(item,"System.AppUserModel.ID");
                                if (String.IsNullOrWhiteSpace(identity)) identity=raw;
                                app=FromPath(Packaged(identity),title);
                                if (app!=null) app=new WindowsApp(app.Name,app.Title,app.FileName,identity);
                            }
                        }
                        if (app==null) continue;
                        if (app.Name.Equals("Update.exe",StringComparison.OrdinalIgnoreCase))
                            app=ResolveShortcut(app,Property(item,"System.Link.Arguments"));
                        else if (Regex.IsMatch(app.Name,@"^(?:rundll32|explorer|cmd|powershell|msiexec|wscript|cscript)\.exe$",RegexOptions.IgnoreCase)
                            && !String.IsNullOrEmpty(Property(item,"System.Link.Arguments"))) continue;
                        if (app!=null && !apps.ContainsKey(app.Name)) apps.Add(app.Name,app);
                    } catch { /* Skip inaccessible entries, settings links and shell commands. */ }
                    finally { Release((object)item); }
                }
            } finally { Release((object)items); Release((object)folder); Release((object)shell); }
            return apps.Values.OrderBy(a=>a.Title,StringComparer.CurrentCultureIgnoreCase).ToArray();
        }
        internal static Task<WindowsApp[]> Installed()
        {
            // Shell enumeration requires an STA and can be slow on large menus.
            var result=new TaskCompletionSource<WindowsApp[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread=new Thread(new ThreadStart(()=>{
                try { result.TrySetResult(Catalog()); }
                catch { result.TrySetResult(new WindowsApp[0]); }
            }));
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground=true;
            thread.Start();
            return result.Task;
        }
    }
}
