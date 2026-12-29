# Only the two pure filter helpers from the pinned user-mode DLL. No driver,
# WinDivert handles, network adapters, WFP sessions or live packets are used.
param([Parameter(Mandatory=$true)][string]$ExePath)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$lib=[Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $ExePath))
$filter=$lib.GetType('ZapretDesktop.ProcessEngine').GetField('TunnelFilter',[Reflection.BindingFlags]'Static,NonPublic').GetRawConstantValue()
Add-Type -AssemblyName System.IO.Compression.FileSystem
$dir=Join-Path $root ('build\process-filter-'+[Guid]::NewGuid().ToString('N'))
$null=New-Item -ItemType Directory -Path $dir
$dll=Join-Path $dir 'WinDivert.dll'
try {
    $bundle=[IO.Compression.ZipFile]::OpenRead((Join-Path $root 'assets\bundle\Flowseal-2.0.0.zip'))
    try {
        $entry=$bundle.GetEntry('zapret-discord-youtube-2.0.0/bin/WinDivert.dll')
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,$dll)
    } finally { $bundle.Dispose() }
    Add-Type -TypeDefinition @'
using System;
using System.Net;
using System.Runtime.InteropServices;
public static class ProcessFilterLab {
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern IntPtr LoadLibraryEx(string path,IntPtr file,int flags);
    [DllImport("kernel32.dll",ExactSpelling=true)]
    static extern IntPtr GetProcAddress(IntPtr library,string function);
    [DllImport("kernel32.dll")]
    static extern bool FreeLibrary(IntPtr library);
    delegate bool Compile(string filter,int layer,IntPtr output,uint max,out IntPtr error,out uint position);
    delegate bool Eval(string filter,byte[] packet,int length,byte[] metadata);

    static bool Match(Eval eval,string filter,string client,string target,bool outbound) {
        byte[] source=IPAddress.Parse(outbound ? client : target).GetAddressBytes();
        byte[] destination=IPAddress.Parse(outbound ? target : client).GetAddressBytes();
        bool v6=source.Length==16;
        int ip=v6 ? 40 : 20;
        var packet=new byte[ip+8];
        if(v6) {
            packet[0]=0x60; packet[5]=8; packet[6]=17; packet[7]=64;
        } else {
            packet[0]=0x45; packet[3]=(byte)packet.Length; packet[8]=64; packet[9]=17;
        }
        source.CopyTo(packet,v6 ? 8 : 12);
        destination.CopyTo(packet,v6 ? 24 : 16);
        packet[ip]=0x32; packet[ip+1]=1; packet[ip+2]=1; packet[ip+3]=0xbb; packet[ip+5]=8;
        var meta=new byte[80]; meta[10]=(byte)((outbound ? 2 : 0)|(v6 ? 16 : 0));
        return eval(filter,packet,packet.Length,meta);
    }
    public static void Check(string path,string filter) {
        var handle=LoadLibraryEx(path,IntPtr.Zero,0x800);
        if(handle==IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        try {
            var compile=(Compile)Marshal.GetDelegateForFunctionPointer(GetProcAddress(handle,"WinDivertHelperCompileFilter"),typeof(Compile));
            var eval=(Eval)Marshal.GetDelegateForFunctionPointer(GetProcAddress(handle,"WinDivertHelperEvalFilter"),typeof(Eval));
            IntPtr error; uint pos;
            if(!compile(filter,0,IntPtr.Zero,0,out error,out pos))
                throw new Exception("Invalid TUN exclusion at "+pos+": "+Marshal.PtrToStringAnsi(error));
            foreach(bool outbound in new[]{true,false}) {
                if(Match(eval,filter,"172.28.97.1","192.0.2.1",outbound) ||
                   !Match(eval,filter,"172.28.98.1","192.0.2.1",outbound) ||
                   Match(eval,filter,"fd17:91:21::1","2001:db8::1",outbound) ||
                   !Match(eval,filter,"fd17:91:22::1","2001:db8::1",outbound))
                    throw new Exception("TUN and non-TUN classification failed");
            }
        }finally{FreeLibrary(handle);}
    }
}
'@
    $stream=[IO.File]::Open($dll,'Open','Read','Read')
    try {
        if ((Get-FileHash -InputStream $stream -Algorithm SHA256).Hash -ne '16ABD6A029E65557C6A309BEA7B13BF81FFF4E193567582E1CDDBF6719F323E0') {throw 'Unexpected WinDivert helper hash'}
        [ProcessFilterLab]::Check($dll,$filter)
    } finally { $stream.Dispose() }
    'PASS WinDivert user-mode compiler and synthetic IPv4/IPv6 matching, both directions, no driver'
} finally {
    if (Test-Path -LiteralPath $dll -PathType Leaf) { Remove-Item -LiteralPath $dll -Force }
    [IO.Directory]::Delete($dir)
}
