# Loopback-only integration with the bundled core. No TUN, WFP or DNS changes.
param([Parameter(Mandatory=$true)][string]$ExePath)
$ErrorActionPreference='Stop'
# Exercise the framework's eager UTF-8 BOM preamble in Process.Start.
[Console]::InputEncoding=[Text.UTF8Encoding]::new($true)
$root=Split-Path $PSScriptRoot
$folder=Join-Path $root ('build\switch-'+[Guid]::NewGuid().ToString('N').Substring(0,10))
$null=New-Item -ItemType Directory -Path "$folder\lists","$folder\vpn"
$lib=[Reflection.Assembly]::LoadFrom((Resolve-Path $ExePath))
$flags=[Reflection.BindingFlags]'Static,NonPublic'
$instance=[Reflection.BindingFlags]'Instance,NonPublic,Public'
$runtime=$lib.GetType('ZapretDesktop.VpnCore')
$core=$runtime.GetConstructor($instance,$null,[type[]]@([string]),$null).Invoke([object[]]@([string]$folder))
$routes=$lib.GetType('ZapretDesktop.DomainRoutes').GetConstructors($instance)[0].Invoke([object[]]@([string]$folder))
$parse=$lib.GetType('ZapretDesktop.VpnImport').GetMethod('Parse',$flags)
Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
public sealed class LoopbackFixture : IDisposable {
    readonly TcpListener listener=new TcpListener(IPAddress.Loopback,0);
    readonly string name;
    volatile bool stopped;
    public volatile bool Failed;
    public int Hits;
    public int Port {get{return ((IPEndPoint)listener.LocalEndpoint).Port;}}
    public LoopbackFixture(string name) {
        this.name=name; listener.Start();
        new Thread(Serve){IsBackground=true}.Start();
    }
    static string Header(Stream s) {
        var b=new StringBuilder(); int c;
        while(b.Length<8192 && (c=s.ReadByte())>=0){ b.Append((char)c); if(c==10 && b.ToString().EndsWith("\r\n\r\n"))return b.ToString(); }
        throw new IOException();
    }
    static void Write(Stream s,string text){var b=Encoding.ASCII.GetBytes(text);s.Write(b,0,b.Length);}
    static void Consume(Stream s,int count){while(count-->0)if(s.ReadByte()<0)throw new IOException();}
    void Serve(){
        while(!stopped) {
            try {
                var socket=listener.AcceptTcpClient();
                ThreadPool.QueueUserWorkItem(delegate{
                    try {
                        using(socket) {
                            socket.ReceiveTimeout=4000;
                            var stream=socket.GetStream();
                            Interlocked.Increment(ref Hits);
                            if(name=="broken")return;
                            if(stream.ReadByte()!=5)throw new IOException();
                            Consume(stream,stream.ReadByte());
                            stream.Write(new byte[]{5,0},0,2);
                            if(stream.ReadByte()!=5 || stream.ReadByte()!=1)throw new IOException();
                            Consume(stream,1);
                            if(stream.ReadByte()!=1 || stream.ReadByte()!=127 || stream.ReadByte()!=0 || stream.ReadByte()!=0 || stream.ReadByte()!=1)throw new IOException();
                            int port=stream.ReadByte()*256+stream.ReadByte();
                            stream.Write(new byte[]{5,0,0,1,127,0,0,1,0,0},0,10);
                            if(port!=19998)throw new IOException();
                            var head=Header(stream);
                            Thread.Sleep(12);
                            Write(stream,"HTTP/1.1 200 OK\r\nContent-Length: "+name.Length+"\r\nConnection: close\r\n\r\n"+(head.StartsWith("HEAD ")?"":name));
                        }
                    } catch(Exception e) {Console.WriteLine("Loopback: "+name+" "+e);Failed=true;}
                });
            }catch{if(!stopped)Failed=true;}
        }
    }
    public static string Read(int port,string key) {
        using(var c=new TcpClient("127.0.0.1",port)){
            c.ReceiveTimeout=5000;
            var stream=c.GetStream();
            Write(stream,"GET http://127.0.0.1:19998/example HTTP/1.1\r\nHost: 127.0.0.1:19998\r\nProxy-Authorization: Basic "+Convert.ToBase64String(Encoding.ASCII.GetBytes("lab:"+key))+"\r\nConnection: close\r\n\r\n");
            string header=Header(stream);
            if(!header.Contains("200"))throw new IOException("unexpected status "+header.Split('\r')[0]);
            return new StreamReader(stream).ReadToEnd();
        }
    }
    [System.Runtime.InteropServices.DllImport("iphlpapi.dll")]
    static extern uint GetExtendedTcpTable([System.Runtime.InteropServices.Out] byte[] bytes,ref int length,
        bool ordered,int family,int table,int reserved);
    static int SocketOwner(int source,int target) {
        // Match only the just-accepted IPv4 loopback pair. No application list,
        // external addresses or unrelated endpoints are kept or printed.
        for(int attempt=0;attempt<6;attempt++){
            int length=0;
            GetExtendedTcpTable(null,ref length,false,2,4,0);
            if(length<4 || length>16777216)throw new IOException("Unexpected owner table size");
            byte[] data=new byte[length];
            if(GetExtendedTcpTable(data,ref length,false,2,4,0)!=0)continue;
            int count=BitConverter.ToInt32(data,0);
            for(int i=0,at=4;i<count && at+24<=length;i++,at+=24){
                if(BitConverter.ToInt32(data,at)!=5 ||
                   BitConverter.ToInt32(data,at+4)!=0x0100007f || BitConverter.ToInt32(data,at+12)!=0x0100007f ||
                   data[at+8]*256+data[at+9]!=source || data[at+16]*256+data[at+17]!=target)continue;
                return BitConverter.ToInt32(data,at+20);
            }
            Thread.Sleep(20);
        }
        throw new IOException("No owner for local test connection");
    }
    public static int OutboundOwner(int port,string key) {
        var receiver=new TcpListener(IPAddress.Loopback,0);
        receiver.Start();
        try {
            int target=((IPEndPoint)receiver.LocalEndpoint).Port;
            using(var client=new TcpClient("127.0.0.1",port)){
                client.ReceiveTimeout=4500;
                var stream=client.GetStream();
                var auth=Convert.ToBase64String(Encoding.ASCII.GetBytes("lab:"+key));
                Write(stream,"GET http://127.0.0.1:"+target+"/check HTTP/1.1\r\nHost: 127.0.0.1:"+target+"\r\nProxy-Authorization: Basic "+auth+"\r\nConnection: close\r\n\r\n");
                var pending=receiver.AcceptTcpClientAsync();
                if(!pending.Wait(4500))throw new IOException("Application route did not reach local destination");
                using(var accepted=pending.Result){
                    accepted.ReceiveTimeout=4000;
                    var server=accepted.GetStream();
                    if(!Header(server).StartsWith("GET /check "))throw new IOException("Wrong endpoint");
                    int pid=SocketOwner(((IPEndPoint)accepted.Client.RemoteEndPoint).Port,target);
                    Write(server,"HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n");
                    if(!Header(stream).Contains("204"))throw new IOException("Local response lost");
                    return pid;
                }
            }
        }finally{receiver.Stop();}
    }
    public static Func<int,string,System.Threading.Tasks.Task<int>> Probe() {
        return delegate(int port,string key) {
            using(var c=new TcpClient("127.0.0.1",port)){
                c.ReceiveTimeout=4000;
                var stream=c.GetStream();
                stream.Write(new byte[]{5,1,2},0,3);
                if(stream.ReadByte()!=5 || stream.ReadByte()!=2)throw new IOException();
                Write(stream,"\x01\x06"+"client"+(char)key.Length+key);
                if(stream.ReadByte()!=1 || stream.ReadByte()!=0)throw new IOException();
                stream.Write(new byte[]{5,1,0,1,127,0,0,1,78,30},0,10);
                if(stream.ReadByte()!=5 || stream.ReadByte()!=0)throw new IOException();
                Consume(stream,1);
                int kind=stream.ReadByte();
                Consume(stream,(kind==1?4:kind==4?16:stream.ReadByte())+2);
                Write(stream,"HEAD / HTTP/1.1\r\nHost: 127.0.0.1:19998\r\nConnection: close\r\n\r\n");
                if(!Header(stream).Contains("200"))throw new IOException();
                return System.Threading.Tasks.Task.FromResult(12);
            }
        };
    }
    public static Func<int,string,System.Threading.Tasks.Task<int>> CancelAfterProbe(CancellationTokenSource stop) {
        return delegate(int port,string key) {
            var task=Probe()(port,key);
            stop.Cancel();
            return task;
        };
    }
    [System.Runtime.InteropServices.DllImport("iphlpapi.dll")]
    static extern uint GetExtendedUdpTable([System.Runtime.InteropServices.Out] byte[] bytes,ref int length,
        bool ordered,int family,int table,int reserved);
    static bool IsUdpOwner(int localPort,int expectedPid) {
        foreach(int family in new[]{2,23}) {
            int length=0;
            GetExtendedUdpTable(null,ref length,false,family,1,0);
            if(length<4 || length>16777216)continue;
            byte[] data=new byte[length];
            if(GetExtendedUdpTable(data,ref length,false,family,1,0)!=0)continue;
            int count=BitConverter.ToInt32(data,0),size=family==2 ? 12 : 28;
            for(int i=0,at=4;i<count && at+size<=length;i++,at+=size) {
                int port=at+size-8;
                if(data[port]*256+data[port+1]==localPort && BitConverter.ToInt32(data,port+4)==expectedPid)return true;
            }
        }
        return false;
    }
    public static void CheckUdp(int entry,string token,UdpClient echo,int expectedPid) {
        using(var client=new TcpClient("127.0.0.1",entry))
        using(var sender=new UdpClient(new IPEndPoint(IPAddress.Loopback,0))) {
            client.ReceiveTimeout=4000;
            var stream=client.GetStream();
            stream.Write(new byte[]{5,1,2},0,3);
            if(stream.ReadByte()!=5 || stream.ReadByte()!=2)throw new IOException("SOCKS negotiation failed");
            Write(stream,"\x01\x03"+"lab"+(char)token.Length+token);
            if(stream.ReadByte()!=1 || stream.ReadByte()!=0)throw new IOException("SOCKS authentication failed");
            stream.Write(new byte[]{5,3,0,1,0,0,0,0,0,0},0,10);
            if(stream.ReadByte()!=5 || stream.ReadByte()!=0)throw new IOException("UDP associate failed");
            Consume(stream,1);
            if(stream.ReadByte()!=1)throw new IOException("non-IPv4 UDP receiver");
            var host=new byte[4];
            for(int i=0;i<4;i++)host[i]=(byte)stream.ReadByte();
            if(!IPAddress.IsLoopback(new IPAddress(host)) && !new IPAddress(host).Equals(IPAddress.Any))throw new IOException("UDP receiver outside test environment");
            int port=stream.ReadByte()*256+stream.ReadByte();
            sender.Client.ReceiveTimeout=5000;
            echo.Client.ReceiveTimeout=5000;
            var local=(IPEndPoint)echo.Client.LocalEndPoint;
            var packet=new byte[]{0,0,0,1,127,0,0,1,(byte)(local.Port/256),(byte)local.Port,70,111,111,42};
            sender.Send(packet,packet.Length,new IPEndPoint(IPAddress.Loopback,port));
            IPEndPoint peer=null;
            var data=echo.Receive(ref peer);
            if(!IPAddress.IsLoopback(peer.Address) || BitConverter.ToString(data)!="46-6F-6F-2A")throw new IOException("unwrapped UDP payload invalid");
            if(expectedPid>0 && !IsUdpOwner(peer.Port,expectedPid))throw new IOException("Wrong owner of UDP application relay");
            data[0]=71;
            echo.Send(data,data.Length,peer);
            var answer=sender.Receive(ref peer);
            if(!IPAddress.IsLoopback(peer.Address) || answer.Length!=14 || BitConverter.ToString(answer,10)!="47-6F-6F-2A")throw new IOException("invalid UDP reply");
        }
    }
    public static int Commits;
    public static Action Commit(bool fail) {return delegate {Interlocked.Increment(ref Commits);if(fail)throw new IOException("fixture");};}
    public void Dispose(){stopped=true;listener.Stop();}
}
'@
$nodeA=[LoopbackFixture]::new('alpha')
$nodeB=[LoopbackFixture]::new('bravo')
$bad=[LoopbackFixture]::new('broken')
$origin=[LoopbackFixture]::new('xhttp')
$localServer=$runtime.GetConstructor($instance,$null,[type[]]@([string],[bool]),$null).Invoke([object[]]@([string]$folder,$true))
$address=[LoopbackFixture]::new('unused')
$xPort=$address.Port
$address.Dispose()
$identity=[Guid]::NewGuid().ToString()
$service=@{
    log=@{loglevel='warning'}
    inbounds=@(@{
        listen='127.0.0.1'; port=$xPort; protocol='vless'
        settings=@{clients=@(@{id=$identity}); decryption='none'}
        streamSettings=@{network='xhttp'; xhttpSettings=@{path='/unit';mode='auto'}}
    })
    # Always return to our own test HTTP stub, never route to the Internet.
    outbounds=@(@{protocol='socks';settings=@{servers=@(@{address='127.0.0.1';port=$origin.Port})}})
} | ConvertTo-Json -Depth 12 -Compress
$inbound=[LoopbackFixture]::new('unused')
$port=$inbound.Port
$inbound.Dispose()
$target=[LoopbackFixture]::Probe()
$cancel=[Threading.CancellationToken]::None
$links="socks5://127.0.0.1:$($nodeA.Port)#Alpha" + [Environment]::NewLine + "socks5://127.0.0.1:$($nodeB.Port)#Bravo" + [Environment]::NewLine + "socks5://127.0.0.1:$($bad.Port)#Broken"
$links+=[Environment]::NewLine+"vless://$identity@127.0.0.1:${xPort}?type=xhttp&path=%2Funit&mode=packet-up#XHTTP"
$nodes=$parse.Invoke($null,@($links,'local',$null)).Nodes
function Invoke-FixtureSwitch([int]$index,[bool]$failSave=$false) {
    $change=$runtime.GetMethod('SwitchChecked',$instance).Invoke($core,@($nodes[$index],[LoopbackFixture]::Commit($failSave),$target,$cancel))
    $null=$change.GetAwaiter().GetResult()
}
function Assert-FixtureServer([string]$expected) {
    $actual=[LoopbackFixture]::Read($port,$key)
    if($actual -ne $expected){throw "Unexpected server $actual, expected $expected"}
    if($mainId -ne $runtime.GetField('process',$instance).GetValue($core).Id){throw 'Tunnel restarted'}
}
try {
    $start=$runtime.GetMethod('StartSelector',$instance).Invoke($core,@($nodes[0],$routes,$true,$cancel,$port,$false))
    $null=$start.GetAwaiter().GetResult()
    if ([Console]::InputEncoding.GetPreamble().Length -ne 3) {throw 'Input encoding was not restored'}
    $mainId=$runtime.GetField('process',$instance).GetValue($core).Id
    $control=$runtime.GetField('selector',$instance).GetValue($core)
    $key=$control.GetType().GetField('Token',$instance).GetValue($control)
    Assert-FixtureServer 'alpha'
    $label=$runtime.GetMethod('RefreshName',$instance)
    $renamed=$parse.Invoke($null,@($links.Replace('#Alpha','#Updated'),'rotated',$null)).Nodes[0]
    if ($label.Invoke($core,@($nodes[0],$nodes[1]))) {throw 'Online update accepted changed connection settings'}
    if (!$label.Invoke($core,@($nodes[0],$renamed)) -or $runtime.GetProperty('ActiveName',$instance).GetValue($core) -ne 'Updated') {throw 'Active rename not applied'}
    Assert-FixtureServer 'alpha'
    Write-Output 'PASS subscription rename keeps the active connection and rejects changed credentials'
    $controller=$control.GetType().GetField('Controller',$instance).GetValue($control)
    $req=[Net.HttpWebRequest]::Create("http://127.0.0.1:$controller/proxies/vpn")
    $req.Proxy=$null
    $req.Timeout=1500
    $denied=$false
    try { $req.GetResponse().Close() } catch [Net.WebException] {
        $denied=$_.Exception.Response.StatusCode -eq 401
        if ($_.Exception.Response) { $_.Exception.Response.Close() }
    }
    if (!$denied) { throw 'Selector API is accessible without authentication' }
    Invoke-FixtureSwitch 1
    Assert-FixtureServer 'bravo'
    foreach ($test in @(2,0)) {
        $rejected=$false
        try { Invoke-FixtureSwitch $test ($test -eq 0) } catch { $rejected=$true; Write-Output "Expected rejection: $($_.Exception.Message)" }
        if(!$rejected){throw 'Broken connection or save failure accepted'}
        if([LoopbackFixture]::Commits -ne $(if ($test -eq 0) {2} else {1})) {throw 'Wrong switch commit order'}
        Assert-FixtureServer 'bravo'
    }
    Invoke-FixtureSwitch 0
    Assert-FixtureServer 'alpha'
    if ($nodeA.Failed -or $nodeB.Failed) { throw 'Unexpected loopback input' }
    $cancelling=[Threading.CancellationTokenSource]::new()
    $commits=[LoopbackFixture]::Commits
    try {
        $switch=$runtime.GetMethod('SwitchChecked',$instance).Invoke($core,@($nodes[1],[LoopbackFixture]::Commit($false),[LoopbackFixture]::CancelAfterProbe($cancelling),$cancelling.Token))
        $cancelled=$false
        try { $null=$switch.GetAwaiter().GetResult() } catch { $cancelled=$switch.IsCanceled }
        if (!$cancelled -or [LoopbackFixture]::Commits -ne $commits) {throw 'Cancelled switch reached commit'}
        Assert-FixtureServer 'alpha'
        Write-Output 'PASS cancellation after successful probe preserves previous selection'
    } finally { $cancelling.Dispose() }
    # A full XHTTP exchange between two real, private Xray instances. No TUN.
    $null=$runtime.GetMethod('Launch',$instance).Invoke($localServer,@('test-origin',[string]$service,$cancel)).GetAwaiter().GetResult()
    Invoke-FixtureSwitch 3
    Assert-FixtureServer 'xhttp'
    if ($origin.Failed -or $origin.Hits -lt 2) {throw 'XHTTP fixture did not receive both probe and proxy traffic'}
    Invoke-FixtureSwitch 0
    Assert-FixtureServer 'alpha'
    Write-Output 'PASS sing-box -> Xray XHTTP -> sing-box, two real Xray processes with local HTTP origin'
    # Use the same probe path and separate authenticated users for two
    # profiles, backed by an isolated pair of local TLS origins.
    Add-Type -Path (Join-Path $PSScriptRoot 'LocalProbeLab.cs')
    $trial=$runtime.GetConstructor($instance,$null,[type[]]@([string]),$null).Invoke([object[]]@([string]$folder))
    $left=[LocalProbeLab]::new()
    $right=[LocalProbeLab]::new()
    try {
        $probes="socks5://127.0.0.1:$($left.Port)#Left"+[Environment]::NewLine+"socks5://127.0.0.1:$($right.Port)#Right"
        $profiles=$parse.Invoke($null,@($probes,'lab',$null)).Nodes
        $batch=[Array]::CreateInstance($nodes[0].GetType(),3)
        $batch[0]=$profiles[0];$batch[1]=$profiles[1];$batch[2]=$nodes[2]
        $null=$runtime.GetMethod('StartTrial',$instance).Invoke($trial,@($batch,$true,$cancel)).GetAwaiter().GetResult()
        $trialApi=$runtime.GetField('selector',$instance).GetValue($trial)
        $measurePort=$trialApi.GetType().GetField('Ports',$instance).GetValue($trialApi)[0]
        $pass=$trialApi.GetType().GetField('Passwords',$instance).GetValue($trialApi)[0]
        $via=$lib.GetType('ZapretDesktop.VpnHttpProbe').GetMethod('ViaWorker',$flags)
        $localUrl=[uri]'https://127.0.0.1:19998/generate_204'
        function Start-LocalProbe([int]$index,[bool]$head,[Threading.CancellationToken]$token,[string]$password) {
            $client=if ($index -eq 1){$right}else{$left}
            return $via.Invoke($null,@($measurePort,('test-'+$index),$password,$localUrl,$head,$token,$client.LocalTls()))
        }
        try {
            $ms=(Start-LocalProbe 0 $false $cancel $pass).GetAwaiter().GetResult()
            if ($ms -lt 12 -or $left.Method -ne 'GET' -or $left.Hits -ne 1 -or $right.Hits) {throw 'GET did not measure complete response through first profile'}
            $ms=(Start-LocalProbe 1 $true $cancel $pass).GetAwaiter().GetResult()
            if ($ms -lt 12 -or $right.Method -ne 'HEAD' -or $right.Hits -ne 1 -or $left.Hits -ne 1) {throw 'HEAD took wrong route'}
        } catch {throw "Trial failed. Left $($left.Error) Right $($right.Error) $_"}
        foreach ($invalid in @("HTTP/1.1 302 Found`r`nLocation: /login`r`n`r`n","HTTP/1.1 200 Login`r`n`r`n","HTTP/1.1 503 Busy`r`n`r`n","HTTP/1.1 204 Partial")) {
            $left.Response=$invalid
            $rejected=$false
            try {$null=(Start-LocalProbe 0 $false $cancel $pass).GetAwaiter().GetResult()} catch {$rejected=$true}
            if (!$rejected) {throw 'A redirect, error page or truncated response was accepted'}
        }
        $before=$bad.Hits
        $rejected=$false
        try {$null=(Start-LocalProbe 2 $false $cancel $pass).GetAwaiter().GetResult()} catch {$rejected=$true}
        if (!$rejected -or $bad.Hits -le $before) {throw 'Bad endpoint did not reach isolated fake server'}
        $before=$left.Hits
        $rejected=$false
        try {$null=(Start-LocalProbe 0 $false $cancel 'wrong').GetAwaiter().GetResult()} catch {$rejected=$true}
        if (!$rejected -or $left.Hits -ne $before) {throw 'Unexpected anonymous route'}
        $left.Response=''
        $stop=[Threading.CancellationTokenSource]::new()
        try {
            $job=Start-LocalProbe 0 $false $stop.Token $pass
            $stop.CancelAfter(200)
            try {$null=$job.GetAwaiter().GetResult()} catch {}
            if (!$job.IsCanceled){throw 'Cancelled request was not aborted'}
        } finally { $stop.Dispose() }
        Assert-FixtureServer 'alpha'
        Write-Output 'PASS GET/HEAD through two isolated, authenticated profiles with local TLS, split headers, 204, redirect, error, auth, truncation and cancellation'
    } finally { $trial.Dispose(); $left.Dispose(); $right.Dispose() }
    # Keep both exits on loopback. Replace the production TUN inbound with
    # a private proxy and remove only the private-network bypass in this lab.
    # A default path to the opposite server detects silent lookup failures.
    $actual=[IO.Path]::GetFileName([Diagnostics.Process]::GetCurrentProcess().MainModule.FileName)
    $routeFile=Join-Path $folder 'lists\routes-apps.tsv'
    $configType=$lib.GetType('ZapretDesktop.VpnConfiguration')
    foreach ($case in @(
        @{name=([IO.Path]::GetFileNameWithoutExtension($actual).ToUpperInvariant()+'.exe');mode='Vpn';fallback='direct';response='bravo'},
        @{name=$actual;mode='Zapret';fallback='vpn';response='alpha'},
        @{name=$actual;mode='Exclude';fallback='vpn';response='alpha'},
        @{name=('other'+$actual);mode='Vpn';fallback='direct';response='alpha'}
    )) {
        $routeCore=$runtime.GetConstructor($instance,$null,[type[]]@([string]),$null).Invoke([object[]]@([string]$folder))
        try {
            [IO.File]::WriteAllText($routeFile,($case.name+[char]9+$case.mode+[char]10))
            $testRoutes=$lib.GetType('ZapretDesktop.DomainRoutes').GetConstructors($instance)[0].Invoke([object[]]@([string]$folder))
            $routeConfig=$configType.GetMethod('Build',$flags).Invoke($null,@($nodes[0],$testRoutes,$false)) | ConvertFrom-Json
            $processRules=@($routeConfig.route.rules | Where-Object process_path_regex)
            if ($processRules.Count -ne 1) {throw 'Expected one generated process rule'}
            $reservation=[LoopbackFixture]::new('unused')
            $labPort=$reservation.Port
            $reservation.Dispose()
            $labKey=[Guid]::NewGuid().ToString('N')
            $processLab=@{
                log=@{level='info'}
                inbounds=@(@{type='mixed';listen='127.0.0.1';listen_port=$labPort;users=@(@{username='lab';password=$labKey})})
                outbounds=@(
                    @{type='socks';version='5';tag='direct';server='127.0.0.1';server_port=$nodeA.Port},
                    @{type='socks';version='5';tag='vpn';server='127.0.0.1';server_port=$nodeB.Port}
                )
                route=@{rules=$processRules;final=$case.fallback}
            } | ConvertTo-Json -Depth 14 -Compress
            $null=$runtime.GetMethod('Launch',$instance).Invoke($routeCore,@('app-lab',[string]$processLab,$cancel)).GetAwaiter().GetResult()
            $observed=[LoopbackFixture]::Read($labPort,$labKey)
            if ($observed -ne $case.response) { throw "Process test $($case.mode) went to $observed, expected $($case.response)" }
        } finally { $routeCore.Dispose() }
    }
    Write-Output 'PASS Windows process match with generated sing-box rules on loopback, VPN, Zapret, direct, case and wrong-name fallback'
    # Test the real combined-mode application relays. The inbound replaces TUN,
    # and every possible exit is restricted to this machine.
    foreach ($case in @(
        @{first='Zapret';second='Exclude';role='zapret-strategy-'},
        @{first='Exclude';second='Zapret';role='zapret-direct-'}
    )) {
        $split=$runtime.GetConstructor($instance,$null,[type[]]@([string]),$null).Invoke([object[]]@([string]$folder))
        $reservation=[LoopbackFixture]::new('unused')
        $splitPort=$reservation.Port
        $reservation.Dispose()
        $children=@()
        try {
            [IO.File]::WriteAllText($routeFile,($actual+[char]9+$case.first+[char]10+'other.exe'+[char]9+$case.second+[char]10+'vpn.exe'+[char]9+'Vpn'+[char]10))
            $splitRoutes=$lib.GetType('ZapretDesktop.DomainRoutes').GetConstructors($instance)[0].Invoke([object[]]@([string]$folder))
            $job=$runtime.GetMethod('StartSelector',$instance).Invoke($split,@($nodes[0],$splitRoutes,$true,$cancel,$splitPort,$true))
            $null=$job.GetAwaiter().GetResult()
            $controller=$runtime.GetField('selector',$instance).GetValue($split)
            $splitKey=$controller.GetType().GetField('Token',$instance).GetValue($controller)
            $workers=$runtime.GetField('applicationRelays',$instance).GetValue($split)
            if ($workers.Length -ne 2) { throw 'Expected a direct and a strategy worker' }
            $owner=[LoopbackFixture]::OutboundOwner($splitPort,$splitKey)
            $matched=$false
            foreach($worker in $workers) {
                $child=$runtime.GetField('process',$instance).GetValue($worker)
                $children+=$child.Id
                if ($child.Id -eq $owner -and $child.ProcessName.StartsWith($case.role)) { $matched=$true }
            }
            if (!$matched) { throw "Combined mode lost $($case.first) application identity" }
            $datagram=[Net.Sockets.UdpClient]::new([Net.IPEndPoint]::new([Net.IPAddress]::Loopback,0))
            try { [LoopbackFixture]::CheckUdp($splitPort,$splitKey,$datagram,$owner) }
            finally { $datagram.Dispose() }
            $binary=$runtime.GetField('file',$instance).GetValue($split)
            $model=$configType.GetMethod('Selector',$flags).Invoke($null,@($controller,$splitRoutes,$true,$binary,"$folder\vpn\xray.exe",0))
            $OutputEncoding=[Text.UTF8Encoding]::new($false)
            [Console]::InputEncoding=$OutputEncoding
            $model | & $binary check --disable-color -c stdin
            if ($LASTEXITCODE) {throw 'Invalid combined TUN configuration'}
            $paired=$model | ConvertFrom-Json
            if (@($paired.route.rules | Where-Object process_path_regex).Count -ne 3 -or
                @($paired.outbounds | Where-Object { $_.tag -in 'app-direct','app-strategy' }).Count -ne 2) {
                throw 'Missing distinct relay routes in production configuration'
            }
            $descriptors=$controller.GetType().GetField('Relays',$instance).GetValue($controller)
            foreach($relay in $descriptors) {
                $relay.GetType().GetMethod('Configuration',$instance).Invoke($relay,@($false)) | & $binary check --disable-color -c stdin
                if ($LASTEXITCODE) {throw 'Invalid production app relay configuration'}
            }
            $paths=$runtime.GetMethod('ActiveEnginePaths',$instance).Invoke($split,$null)
            if ($paths.Count -ne 3 -or @($paths | Where-Object { !(Test-Path -LiteralPath $_ -PathType Leaf) }).Count) {
                throw 'Session protection must only include verified running engine paths'
            }
        } finally { $split.Dispose() }
        foreach($childId in $children) {
            if (Get-Process -Id $childId -ErrorAction SilentlyContinue) {throw 'Application worker survived disconnect'}
        }
    }
    Write-Output 'PASS combined routing, physical TCP and UDP owner is the intended direct or Zapret relay, session engine paths, config check and teardown'
    # Use a second independent selector with a private authenticated peer for UDP.
    $relay=$runtime.GetConstructor($instance,$null,[type[]]@([string]),$null).Invoke([object[]]@([string]$folder))
    $udpCore=$runtime.GetConstructor($instance,$null,[type[]]@([string]),$null).Invoke([object[]]@([string]$folder))
    $echo=[Net.Sockets.UdpClient]::new([Net.IPEndPoint]::new([Net.IPAddress]::Loopback,0))
    try {
        $echoPort=$echo.Client.LocalEndPoint.Port
        $reserved=[LoopbackFixture]::new('unused')
        $testEntry=$reserved.Port
        $relayPort=$control.GetType().GetField('Ports',$instance).GetValue($control)[1]
        $reserved.Dispose()
        $relayKey=[Guid]::NewGuid().ToString('N')
        $relayConfig=@{
            log=@{level='info'}
            inbounds=@(@{type='socks';listen='127.0.0.1';listen_port=$relayPort;users=@(@{username='udp';password=$relayKey})})
            outbounds=@(@{type='direct';tag='echo'})
            route=@{rules=@(@{ip_cidr=@('127.0.0.1/32');port=$echoPort;action='route';outbound='echo'},@{action='reject'})}
        } | ConvertTo-Json -Depth 10 -Compress
        $null=$runtime.GetMethod('Launch',$instance).Invoke($relay,@('udp',[string]$relayConfig,$cancel)).GetAwaiter().GetResult()
        $profile=$parse.Invoke($null,@("socks5://udp:$relayKey@127.0.0.1:$relayPort#UDP",'udp',$null)).Nodes[0]
        $task=$runtime.GetMethod('StartSelector',$instance).Invoke($udpCore,@($profile,$routes,$true,$cancel,$testEntry,$false))
        $null=$task.GetAwaiter().GetResult()
        $udpApi=$runtime.GetField('selector',$instance).GetValue($udpCore)
        $udpKey=$udpApi.GetType().GetField('Token',$instance).GetValue($udpApi)
        [LoopbackFixture]::CheckUdp($testEntry,$udpKey,$echo,0)
        Write-Output 'PASS UDP round trip through selector, authenticated worker and private local relay'
    } finally { $udpCore.Dispose(); $relay.Dispose(); $echo.Dispose() }
    $configType=$lib.GetType('ZapretDesktop.VpnConfiguration')
    $binary=$runtime.GetField('file',$instance).GetValue($core)
    foreach($all in @($true,$false)){
        $config=$configType.GetMethod('Selector',$flags).Invoke($null,@($control,$routes,$all,$binary,"$folder\vpn\xray.exe",0))
        $OutputEncoding=[Text.UTF8Encoding]::new($false)
        [Console]::InputEncoding=$OutputEncoding
        $config | & $binary check -c stdin
        if($LASTEXITCODE){throw 'Invalid production TUN configuration'}
        if ($config -match '"(youtube\.com|googlevideo\.com|discord\.com)"') {
            throw 'Zapret defaults must not bypass a VPN-only tunnel'
        }
    }
    # Combined mode also needs its default service list when there are no app rules.
    $apps=$routes.GetType().GetField('Apps',$instance).GetValue($routes)
    $combined=$control.GetType().GetConstructor($instance,$null,[type[]]@($apps.GetType()),$null).Invoke([object[]]@($apps))
    try {
        if ($combined.GetType().GetField('SplitApplications',$instance).GetValue($combined)) {throw 'Expected no application rules'}
        $config=$configType.GetMethod('Selector',$flags).Invoke($null,@($combined,$routes,$true,$binary,"$folder\vpn\xray.exe",0))
        $config | & $binary check --disable-color -c stdin
        if ($LASTEXITCODE) {throw 'Invalid combined service route configuration'}
        $model=$config | ConvertFrom-Json
        foreach($domain in @('youtube.com','googlevideo.com','discord.com','discordapp.net')) {
            $rule=@($model.route.rules | Where-Object { $_.domain_suffix -contains $domain })
            $dnsRule=@($model.dns.rules | Where-Object { $_.domain_suffix -contains $domain })
            if ($rule.Count -ne 1 -or $rule[0].outbound -ne 'direct' -or
                $dnsRule.Count -ne 1 -or $dnsRule[0].server -ne 'base') {throw "Wrong default service path for $domain"}
        }
        Write-Output 'PASS YouTube and Discord default to Zapret in combined mode, VPN-only has no new exclusions'
    } finally { $combined.Dispose() }
    $null=$runtime.GetMethod('StopAsync',$instance).Invoke($core,$null).GetAwaiter().GetResult()
    if ($runtime.GetProperty('Running',$instance).GetValue($core) -or $runtime.GetField('selector',$instance).GetValue($core)) {throw 'Async shutdown did not release all workers'}
    Write-Output 'PASS nonblocking shutdown detached the selector and workers'
    Write-Output 'PASS real loopback traffic A -> B -> rejected endpoint -> rejected save -> A, same controller PID. TUN configs checked only.'
} finally {
    $core.Dispose(); $localServer.Dispose(); $origin.Dispose(); $nodeA.Dispose(); $nodeB.Dispose(); $bad.Dispose()
    # The path is freshly created by this invocation. Never recurse into an unexpected directory.
    $base=[IO.Path]::GetFullPath((Join-Path $root 'build'))
    $targetPath=[IO.Path]::GetFullPath($folder)
    if ((Split-Path $targetPath) -eq $base -and (Split-Path $targetPath -Leaf) -match '^switch-[0-9a-f]{10}$') {
        Remove-Item -LiteralPath $targetPath -Force -Recurse
    }
}
