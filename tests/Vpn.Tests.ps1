param([Parameter(Mandatory=$true)][string]$ExePath)
$ErrorActionPreference='Stop'
# Keep the native stdin pipeline free of the UTF-8 BOM on Windows PowerShell runners.
$OutputEncoding=[Text.UTF8Encoding]::new($false)
[Console]::InputEncoding=$OutputEncoding
$root=Split-Path $PSScriptRoot
$folder=Join-Path $root ('build\vpn-tests-'+[Guid]::NewGuid().ToString('N'))
$lib=[Reflection.Assembly]::LoadFrom((Resolve-Path $ExePath))
$flags=[Reflection.BindingFlags]'Static,NonPublic'
$instance=[Reflection.BindingFlags]'Instance,NonPublic,Public'
$parse=$lib.GetType('ZapretDesktop.VpnImport').GetMethod('Parse',$flags)
$build=$lib.GetType('ZapretDesktop.VpnConfiguration').GetMethod('Build',$flags)
$runtime=$lib.GetType('ZapretDesktop.VpnCore')
$version=$runtime.GetField('Version',$flags).GetRawConstantValue()
$null=New-Item -ItemType Directory -Path "$folder\lists","$folder\vpn"
$exe=Join-Path $folder "vpn\sing-box-$version.exe"
$core=$runtime.GetConstructor($instance,$null,[type[]]@([string]),$null).Invoke([object[]]@([string]$folder))
$runtime.GetMethod('Extract',$instance).Invoke($core,$null)
$xray=$runtime.GetConstructor($instance,$null,[type[]]@([string],[bool]),$null).Invoke([object[]]@([string]$folder,$true))
$runtime.GetMethod('Extract',$instance).Invoke($xray,$null)
$helper=Join-Path "$folder\vpn" $runtime.GetField('XrayFile',$flags).GetRawConstantValue()
[IO.File]::WriteAllText("$folder\lists\list-vpn-user.txt","example.org")
[IO.File]::WriteAllText("$folder\lists\routes-apps.tsv","Browser [1]+.exe`tVpn`nMedia.exe`tZapret`nNotes.exe`tExclude`n")
[IO.File]::WriteAllText("$folder\lists\list-exclude-user.txt","direct.example.org")
$routes=$lib.GetType('ZapretDesktop.DomainRoutes').GetConstructors($instance)[0].Invoke([object[]]@([string]$folder))
$links=$lib.GetType('ZapretDesktop.FeatureTests').GetMethod('VpnLinks',$flags).Invoke($null,$null)
$sub=$parse.Invoke($null,@($links,'fixture',$null))
if ($sub.Nodes.Count -ne 8) { throw 'Missing server' }
foreach ($node in $sub.Nodes) {
    $worker=$lib.GetType('ZapretDesktop.VpnConfiguration').GetMethod('Worker',$flags).Invoke($null,@($node,21002,'fixture-worker',$false))
    $worker | & $exe check --disable-color -c stdin
    if ($LASTEXITCODE) { throw "Invalid worker for $($node.Name)" }
    foreach ($all in @($true,$false)) {
        $json=$build.Invoke($null,@($node,$routes,$all))
        $json | & $exe check --disable-color -c stdin
        if ($LASTEXITCODE) { throw "Invalid configuration for $($node.Name)" }
    }
}
$model=$json | ConvertFrom-Json
$byApp=@($model.route.rules | Where-Object process_path_regex)
$byDns=@($model.dns.rules | Where-Object process_path_regex)
if($byApp.Count -ne 2 -or $byDns.Count -ne 2 -or $byApp[0].outbound -ne 'vpn' -or $byApp[1].outbound -ne 'direct' -or
   $byDns[0].server -ne 'remote' -or $byDns[1].server -ne 'base' -or
   'C:\Browser [1]+.EXE' -notmatch $byApp[0].process_path_regex[0] -or 'fakeBrowser [1]+.exe' -match $byApp[0].process_path_regex[0] -or
   $json.IndexOf('process_path_regex') -gt $json.IndexOf('domain_suffix')) {throw 'App routes do not take precedence'}
Write-Output 'PASS Windows app rules and DNS precede domains, with exact executable matching'
# Validate generated clients, including userspace WireGuard, without starting them.
$fixtures=$lib.GetType('ZapretDesktop.FeatureTests').GetMethod('AdditionalProfiles',$flags).Invoke($null,$null)
$workerMethod=$lib.GetType('ZapretDesktop.VpnConfiguration').GetMethod('Worker',$flags)
$checked=0
$group=New-Object 'System.Collections.Generic.List[object]'
foreach ($fixture in $fixtures) {
    $servers=$parse.Invoke($null,@($fixture,'extra',$null)).Nodes
    foreach($server in $servers) {
        $worker=$workerMethod.Invoke($null,@($server,21002,'fixture-worker',$false))
        $worker | & $exe check --disable-color -c stdin
        if ($LASTEXITCODE) {throw "Invalid worker for extended profile $checked"}
        $group.Add($server)
        $checked++
    }
}
Write-Output "PASS $checked extended profiles validated offline"
# Only run an empty core. No inbounds, TUN, DNS, interface detection or external requests.
$import=$lib.GetType('ZapretDesktop.VpnImport')
$link="vless://c4db71d2-8d3c-4cfd-aef4-3c33d96bc8af@edge.example:443?security=reality&type=xhttp&pbk=HhEBLCN3X9aA0Dkf73rA6g6J0SQHNdRNPk7HFfNMSWg&sid=abcd&fp=chrome&sni=edge.example&path=%2Fx&mode=auto#Reality"
$selected=$parse.Invoke($null,@($link,'fixture',$null)).Nodes[0]
$config=$import.GetMethod('XrayConfig',$flags).Invoke($null,@($selected,12543,'example'))
$config | & $helper run -test -config stdin:
if ($LASTEXITCODE) { throw 'XHTTP config rejected' }
$splitInput=$lib.GetType('ZapretDesktop.FeatureTests').GetMethod('SplitProfile',$flags).Invoke($null,$null)
$splitNode=$parse.Invoke($null,@($splitInput,'split',$null)).Nodes[0]
$splitConfig=$workerMethod.Invoke($null,@($splitNode,21004,'fixture-downlink',$false))
if ($splitConfig -notmatch 'downloadSettings' -or $splitConfig -match 'untrusted-interface') {throw 'Downlink settings did not survive sanitization'}
$splitConfig | & $helper run -test -config stdin:
if ($LASTEXITCODE) {throw 'XHTTP downlink rejected'}
Write-Output 'PASS XHTTP independent download transport'
$group.Add($splitNode)
$group.Add($selected)
$group.Add($parse.Invoke($null,@($link.Replace('Reality','Extra'),'fixture',$null)).Nodes[0])
$apiType=$lib.GetType('ZapretDesktop.VpnSelector')
$api=$apiType.GetConstructor($instance,$null,[type[]]@(),$null).Invoke($null)
try {
    $arr=[Array]::CreateInstance($selected.GetType(),$group.Count)
    for ($i=0; $i -lt $arr.Length; $i++) { $arr[$i]=$group[$i] }
    $plans=$lib.GetType('ZapretDesktop.VpnConfiguration').GetMethod('Trial',$flags).Invoke($null,@($api,$arr,$false))
    $trial=$plans[0] | ConvertFrom-Json
    if ($plans[0] -match '"tun"|"auto_route"|"clash_api"' -or $trial.inbounds.Count -ne 1 -or
        $trial.inbounds[0].listen -ne '127.0.0.1' -or $trial.inbounds[0].type -ne 'socks' -or
        $trial.inbounds[0].users.Count -ne $arr.Length -or $trial.route.rules.Count -ne $arr.Length+1 -or
        $trial.route.rules[-1].action -ne 'reject'){ throw 'Unexpected interface in latency worker' }
    for ($i=0; $i -lt $arr.Length; $i++){
        $identity=$trial.inbounds[0].users[$i]
        $route=$trial.route.rules[$i]
        if ($identity.password.Length -lt 32 -or $identity.username -ne ('test-'+$i) -or $route.auth_user -ne $identity.username -or
            $route.outbound -ne $identity.username -or $route.port -ne 443 -or $route.network -ne 'tcp') { throw 'Profile may use another outbound' }
    }
    $plans[0] | & $exe check --disable-color -c stdin
    if ($LASTEXITCODE) {throw 'Invalid sing-box latency group'}
    $plans[1] | & $helper run -test -config stdin:
    if ($LASTEXITCODE) {throw 'Invalid Xray latency group'}
    Write-Output "PASS group with $($arr.Length) nodes, no TUN and no public listeners"
} finally { $api.Dispose() }
$bridge=$import.GetMethod('Bridge',$flags).Invoke($null,@('fixture',12543,'example'))
if ($config -notmatch 'https\+local' -or $config -notmatch '"domainStrategy":"ForceIP"') { throw 'Xray server resolution would depend on the active tunnel' }
$build.Invoke($null,@($bridge,$routes,$true)) | & $exe check -c stdin
if ($LASTEXITCODE) { throw 'Bridge config rejected' }
try {
    $task=$runtime.GetMethod('Launch',$instance).Invoke($xray,@('fixture','{"log":{"loglevel":"warning"}}',[Threading.CancellationToken]::None))
    $task.GetAwaiter().GetResult()
    if (!$runtime.GetProperty('Running',$instance).GetValue($xray)) { throw 'Xray did not start' }
} finally { $xray.Dispose() }
Remove-Item -LiteralPath $helper
try {
    $task=$runtime.GetMethod('Launch',$instance).Invoke($core,@('fixture','{"log":{"level":"info"}}',[Threading.CancellationToken]::None))
    $task.GetAwaiter().GetResult()
    if (!$runtime.GetProperty('Running',$instance).GetValue($core)) { throw 'Core not running' }
} finally { $core.Dispose() }
if ($runtime.GetProperty('Running',$instance).GetValue($core)) { throw 'Core not stopped' }
Remove-Item -LiteralPath $exe
Write-Output "PASS $($sub.Nodes.Count*3) offline sing-box checks and empty process lifecycle"
