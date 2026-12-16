<#
    VPS-Hotspot V2 引擎单元测试
    - 不需要管理员权限、不联网、不修改系统
    - 用法：powershell -NoProfile -ExecutionPolicy Bypass -File test-vps-hotspot-engine.ps1
    - 全部通过时退出码 0，任一失败退出码 1
#>
[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$script:EnginePath = Join-Path $PSScriptRoot 'vps-hotspot-engine.ps1'
$script:TempRoot = Join-Path $env:TEMP ('vps-hotspot-v2-test-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $script:TempRoot | Out-Null

. $script:EnginePath -Library -AppRoot $script:TempRoot

$script:Passed = 0
$script:Failed = 0
$script:Failures = @()

function Assert-Equal {
    param([Parameter(Mandatory)][string]$Name, $Actual, $Expected)
    if ($Actual -ceq $Expected) {
        $script:Passed++
        Write-Host "  PASS  $Name" -ForegroundColor Green
    }
    else {
        $script:Failed++
        $script:Failures += "$Name （期望 [$Expected]，实际 [$Actual]）"
        Write-Host "  FAIL  $Name （期望 [$Expected]，实际 [$Actual]）" -ForegroundColor Red
    }
}

function Assert-True {
    param([Parameter(Mandatory)][string]$Name, [Parameter(Mandatory)][bool]$Value)
    Assert-Equal -Name $Name -Actual $Value -Expected $true
}

function Assert-Contains {
    param([Parameter(Mandatory)][string]$Name, [Parameter(Mandatory)][string]$Haystack, [Parameter(Mandatory)][string]$Needle)
    Assert-True -Name $Name -Value ($Haystack.Contains($Needle))
}

function Assert-NotContains {
    param([Parameter(Mandatory)][string]$Name, [Parameter(Mandatory)][string]$Haystack, [Parameter(Mandatory)][string]$Needle)
    Assert-True -Name $Name -Value (-not $Haystack.Contains($Needle))
}

function Assert-Throws {
    param([Parameter(Mandatory)][string]$Name, [Parameter(Mandatory)][scriptblock]$ScriptBlock)
    $threw = $false
    try { & $ScriptBlock } catch { $threw = $true }
    Assert-True -Name $Name -Value $threw
}

# 32 字节确定性“假”密钥（仅测试用）
$fakePrivateKey = [Convert]::ToBase64String((1..32 | ForEach-Object { [byte]$_ }))
$fakePublicKey  = [Convert]::ToBase64String((101..132 | ForEach-Object { [byte]$_ }))

Write-Host ''
Write-Host '== 1. 出口判定 =='
Assert-True  '出口匹配（一致 IPv4）' (Test-VpsHotspotEgress -Actual '198.51.100.9' -Expected '198.51.100.9')
Assert-True  '出口不匹配判定为假' (-not (Test-VpsHotspotEgress -Actual '203.0.113.8' -Expected '198.51.100.9'))
Assert-True  '出口为空判定为假' (-not (Test-VpsHotspotEgress -Actual $null -Expected '198.51.100.9'))
Assert-True  '出口非 IP 判定为假' (-not (Test-VpsHotspotEgress -Actual 'hello' -Expected '198.51.100.9'))

Write-Host ''
Write-Host '== 2. 会话模式策略 =='
Assert-Equal '隧道可用 -> 走 WireGuard' (Get-VpsHotspotSessionDecision -TunnelUp $true) 'WireGuard'
Assert-Equal '隧道不可用 -> 停止（不回退宽带）' (Get-VpsHotspotSessionDecision -TunnelUp $false) 'Stop'

Write-Host ''
Write-Host '== 3. 会话监控策略 =='
Assert-Equal '核心+出口+热点全正常 -> 继续' (Get-VpsHotspotSessionMonitorAction -CoreRunning $true -EgressValid $true -HotspotActive $true) 'Continue'
Assert-Equal '核心死亡 -> 停止' (Get-VpsHotspotSessionMonitorAction -CoreRunning $false -EgressValid $true) 'Stop'
Assert-Equal '出口异常 -> 停止' (Get-VpsHotspotSessionMonitorAction -CoreRunning $true -EgressValid $false) 'Stop'
Assert-Equal '热点关闭 -> 停止' (Get-VpsHotspotSessionMonitorAction -CoreRunning $true -EgressValid $true -HotspotActive $false) 'Stop'

Write-Host ''
Write-Host '== 4. IPv4 与 WireGuard 密钥校验 =='
Assert-True  '合法 IPv4' (Test-VpsHotspotIpv4 -Text '10.66.66.2')
Assert-True  '非 IP 拒绝' (-not (Test-VpsHotspotIpv4 -Text 'abc'))
Assert-True  '空值拒绝' (-not (Test-VpsHotspotIpv4 -Text ''))
Assert-True  '超范围 IP 拒绝' (-not (Test-VpsHotspotIpv4 -Text '999.1.1.1'))
Assert-True  '合法 32 字节密钥' (Test-VpsHotspotWireGuardKey -Key $fakePrivateKey)
Assert-True  '长度错误密钥拒绝' (-not (Test-VpsHotspotWireGuardKey -Key 'QUJD'))
Assert-True  '非 base64 密钥拒绝' (-not (Test-VpsHotspotWireGuardKey -Key '!!!not-base64!!!'))
Assert-True  '空密钥拒绝' (-not (Test-VpsHotspotWireGuardKey -Key $null))

Write-Host ''
Write-Host '== 5. 隧道地址拆分 =='
Assert-Equal '带 /32 前缀拆分' (Split-VpsHotspotAddress -CidrText '10.66.66.2/32') '10.66.66.2'
Assert-Equal '带 /24 前缀拆分' (Split-VpsHotspotAddress -CidrText '10.66.66.2/24') '10.66.66.2'
Assert-Equal '无前缀原样' (Split-VpsHotspotAddress -CidrText '10.66.66.2') '10.66.66.2'
Assert-Throws '非法地址抛错' { Split-VpsHotspotAddress -CidrText 'abc/32' | Out-Null }

Write-Host ''
Write-Host '== 6. 服务器地址解析（不联网部分）=='
Assert-Equal 'IPv4 字面量直通' (Resolve-VpsHotspotEndpoint -Server '203.0.113.7') '203.0.113.7'
Assert-Throws 'IPv6 字面量拒绝' { Resolve-VpsHotspotEndpoint -Server '::1' | Out-Null }

Write-Host ''
Write-Host '== 7. 配置合并与默认值 =='
$minimalConfig = [PSCustomObject]@{
    hotspot  = [PSCustomObject]@{ ssid = 'Test'; password = '12345678' }
    wireguard = [PSCustomObject]@{
        server = '203.0.113.7'
        port = 51820
        serverPublicKey = $fakePublicKey
        clientPrivateKey = $fakePrivateKey
        clientAddress = '10.66.66.2/32'
    }
    egress = [PSCustomObject]@{ expectedIpv4 = '198.51.100.9' }
}
$resolved = Resolve-VpsHotspotConfig -Config $minimalConfig
Assert-Equal '默认混合端口 17898' $resolved.MixedPort 17898
Assert-Equal '默认 DNS 端口 15354' $resolved.DnsPort 15354
Assert-Equal '默认热点网段' $resolved.HotspotCidr '192.168.137.0/24'
Assert-Equal '默认 TUN 网卡名' $resolved.TunAlias 'VPS-Hotspot-V2-TUN'
Assert-Equal '默认 MTU 1420' $resolved.Mtu 1420
Assert-Equal '默认保活 25' $resolved.Keepalive 25
Assert-Equal '默认核心版本 1.19.35' $resolved.CoreVersion '1.19.35'
Assert-Equal '隧道地址拆分正确' $resolved.ClientAddressIp '10.66.66.2'
Assert-True  '默认启用 IPv6 加固' $resolved.Ipv6Hardening
Assert-True  '默认包含下载镜像' ($resolved.CoreMirrors.Count -ge 1)
Assert-Equal '镜像带版本占位符' ($resolved.CoreMirrors[0] -like '*{version}*') $true
Assert-True  '完整配置通过校验' (Assert-VpsHotspotConfigValid -Config $resolved)

Write-Host ''
Write-Host '== 8. 配置校验的拒绝场景 =='
$bad = Resolve-VpsHotspotConfig -Config $minimalConfig
$bad1 = $resolved.PSObject.Copy()
$bad1.HotspotSsid = ''
Assert-Throws 'SSID 为空拒绝' { Assert-VpsHotspotConfigValid -Config $bad1 | Out-Null }
$bad2 = $resolved.PSObject.Copy()
$bad2.HotspotPassword = '123'
Assert-Throws '密码过短拒绝' { Assert-VpsHotspotConfigValid -Config $bad2 | Out-Null }
$bad3 = $resolved.PSObject.Copy()
$bad3.ServerPublicKey = 'abc'
Assert-Throws '服务器公钥格式错误拒绝' { Assert-VpsHotspotConfigValid -Config $bad3 | Out-Null }
$bad4 = $resolved.PSObject.Copy()
$bad4.ExpectedIpv4 = 'not-an-ip'
Assert-Throws '期望出口非 IP 拒绝' { Assert-VpsHotspotConfigValid -Config $bad4 | Out-Null }
$bad5 = $resolved.PSObject.Copy()
$bad5.MixedPort = 70000
Assert-Throws '端口越界拒绝' { Assert-VpsHotspotConfigValid -Config $bad5 | Out-Null }

Write-Host ''
Write-Host '== 9. 运行时 YAML 生成 =='
$resolved | Add-Member -NotePropertyName ServerResolved -NotePropertyValue '203.0.113.7' -Force
$yaml = New-VpsHotspotYaml -Config $resolved
Assert-Contains 'YAML 含混合端口' $yaml 'mixed-port: 17898'
Assert-Contains 'YAML 含 TUN 网卡名' $yaml 'device: VPS-Hotspot-V2-TUN'
Assert-Contains 'YAML 含服务器地址' $yaml 'server: 203.0.113.7'
Assert-Contains 'YAML 含服务器公钥' $yaml ("public-key: $fakePublicKey")
Assert-Contains 'YAML 含客户端私钥' $yaml ("private-key: $fakePrivateKey")
Assert-Contains 'YAML 含客户端隧道 IP' $yaml 'ip: 10.66.66.2'
Assert-Contains 'YAML 含 DNS 劫持' $yaml 'dns-hijack:'
Assert-Contains 'YAML 含规则 1（服务器直连）' $yaml 'IP-CIDR,203.0.113.7/32,DIRECT,no-resolve'
Assert-Contains 'YAML 含规则 2（本机探针）' $yaml 'SRC-IP-CIDR,127.0.0.1/32,VPS-Hotspot-WG,no-resolve'
Assert-Contains 'YAML 含规则 3（全部隧道）' $yaml 'MATCH,VPS-Hotspot-WG'
Assert-NotContains 'YAML 无残留占位符' $yaml '__'
Assert-True  'YAML 规则共 3 条' (@($yaml -split "\r?\n" | Where-Object { $_ -match '^  - (IP-CIDR|SRC-IP-CIDR|MATCH),' }).Count -eq 3)
Assert-True  'YAML 只有一条 MATCH 规则' (@($yaml -split "\r?\n" | Where-Object { $_ -match '^  - MATCH,' }).Count -eq 1)
Assert-NotContains '未配置时不含强制网卡' $yaml 'interface-name'

$resolvedWithIface = $resolved.PSObject.Copy()
$resolvedWithIface.InterfaceName = 'WLAN'
$yaml2 = New-VpsHotspotYaml -Config $resolvedWithIface
Assert-Contains '配置了强制网卡时写入' $yaml2 'interface-name: WLAN'

Write-Host ''
Write-Host '== 10. 策略说明（写入 YAML 的规则顺序不得改变）=='
$ruleLines = @($yaml -split "\r?\n" | Where-Object { $_ -match '^  - (IP-CIDR|SRC-IP-CIDR|MATCH),' })
Assert-Equal '第 1 条为服务器直连规则' $ruleLines[0] '  - IP-CIDR,203.0.113.7/32,DIRECT,no-resolve'
Assert-Equal '第 2 条为本机探针规则' $ruleLines[1] '  - SRC-IP-CIDR,127.0.0.1/32,VPS-Hotspot-WG,no-resolve'
Assert-Equal '第 3 条为兜底隧道规则' $ruleLines[2] '  - MATCH,VPS-Hotspot-WG'

Write-Host ''
Write-Host '== 11. -Check 探测（无配置时不抛错、返回 NotReady）=='
# 函数体内有 Format-List 展示输出，返回值取输出数组最后一个元素
$checkResult = @(Invoke-VpsHotspotCheck)[-1]
Assert-Equal '无配置时状态为 NotReady' $checkResult.Status 'NotReady'
$configItem = @($checkResult.Items | Where-Object { $_.Step -eq 'Config' })
Assert-True  '无配置时 Config 项判定失败' (-not $configItem[0].Ok)
Assert-True  'Check 写出结果文件' (Test-Path -LiteralPath $script:CheckPath)

Write-Host ''
Write-Host '== 12. 核心下载残留文件判定 =='
Assert-True  '有残留且版本一致 -> 可续传' (Test-VpsHotspotCorePartFileUsable -ZipExists $true -StoredVersion '1.19.35' -Version '1.19.35')
Assert-True  '有残留但缺版本标记 -> 丢弃' (-not (Test-VpsHotspotCorePartFileUsable -ZipExists $true -StoredVersion $null -Version '1.19.35'))
Assert-True  '版本不一致 -> 丢弃' (-not (Test-VpsHotspotCorePartFileUsable -ZipExists $true -StoredVersion '1.19.36' -Version '1.19.35'))
Assert-True  '无残留 -> 直接全新下载' (Test-VpsHotspotCorePartFileUsable -ZipExists $false -StoredVersion $null -Version '1.19.35')
Assert-True  '版本标记为空串 -> 丢弃' (-not (Test-VpsHotspotCorePartFileUsable -ZipExists $true -StoredVersion '' -Version '1.19.35'))

Write-Host ''
Write-Host '======================================='
Write-Host "通过 $($script:Passed) 项，失败 $($script:Failed) 项"
if ($script:Failed -gt 0) {
    $script:Failures | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
    exit 1
}
Write-Host '全部通过。' -ForegroundColor Green
exit 0
