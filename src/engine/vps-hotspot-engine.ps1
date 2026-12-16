<#
    VPS-Hotspot V2 引擎（公开版）
    ===========================
    职责：本机侧的全部动作 —— 一键部署（下载 mihomo 核心）、会话开启/关闭、
          状态查询、部署前检查、卸载。VPS 侧配置由用户按 wiki 自行完成。

    架构（会话模式）：
      手机 → Windows 移动热点 → 独立 mihomo 核心（TUN）→ WireGuard → VPS → 固定出口
      - 进入 TUN 的所有流量一律走 WireGuard（含本机电脑流量，属已声明副作用）
      - 隧道断 = 断网（fail-close），绝不回退本机宽带
      - 移动热点只负责 Wi-Fi/DHCP；ICS 在会话中会被禁用，改由 IP 转发承载

    安全约定：
      - WireGuard 私钥只存在于本机 config.json 与运行时 mihomo.yaml，绝不出现在
        任何 Write-Host 输出、日志或状态文件中
      - 本文件与仓库中任何文件都不含真实密钥

    用法：
      powershell -NoProfile -ExecutionPolicy Bypass -File vps-hotspot-engine.ps1 -Deploy
      ... -Start | -Stop | -Status | -Check | -Uninstall [-RemoveConfig] [-RemoveCore]
      ... -Library   （点源加载，仅定义函数，不执行任何动作）
      -AppRoot <路径>  应用根目录（默认 = 本文件所在目录的上级目录）

    单元测试：test-vps-hotspot-engine.ps1（不联网、不需要管理员）
#>
[CmdletBinding()]
param(
    [switch]$Library,
    [switch]$Deploy,
    [switch]$Start,
    [switch]$Stop,
    [switch]$Status,
    [switch]$Check,
    [switch]$Uninstall,
    [switch]$RemoveConfig,
    [switch]$RemoveCore,
    [string]$AppRoot
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# ---------------------------------------------------------------------------
# 路径与常量
# ---------------------------------------------------------------------------
$script:EngineDir = $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($AppRoot)) {
    $script:AppRoot = Split-Path -Parent $PSScriptRoot
}
else {
    $script:AppRoot = $AppRoot.TrimEnd('\', '/')
}

$script:ConfigPath   = Join-Path $script:AppRoot 'config.json'
$script:CoreDir      = Join-Path $script:AppRoot 'core'
$script:CorePath     = Join-Path $script:CoreDir 'mihomo.exe'
$script:RuntimeDir   = Join-Path $script:AppRoot 'runtime'
$script:DataDir      = Join-Path $script:RuntimeDir 'data'
$script:YamlPath     = Join-Path $script:RuntimeDir 'mihomo.yaml'
$script:StateDir     = Join-Path $script:AppRoot 'state'
$script:StatePath    = Join-Path $script:StateDir 'session.json'
$script:ResultPath   = Join-Path $script:StateDir 'result.json'
$script:CheckPath    = Join-Path $script:StateDir 'check-result.json'
$script:DeployPath   = Join-Path $script:StateDir 'deploy-result.json'
$script:LogDir       = Join-Path $script:AppRoot 'logs'
$script:ErrorLogPath = Join-Path $script:LogDir 'engine-error.log'
$script:CoreOutLog   = Join-Path $script:LogDir 'core.stdout.log'
$script:CoreErrLog   = Join-Path $script:LogDir 'core.stderr.log'

$script:FirewallGroup = 'VPS-Hotspot-V2-FailClose'
$script:ProxyName     = 'VPS-Hotspot-WG'

# ---------------------------------------------------------------------------
# 基础工具
# ---------------------------------------------------------------------------
function Assert-VpsHotspotAdministrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = [Security.Principal.WindowsPrincipal]::new($identity)
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw '需要管理员权限。请通过程序主界面操作并同意 UAC 提示。'
    }
}

function Read-VpsHotspotJsonFile {
    param([Parameter(Mandatory)][string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) {
        return $null
    }
    return Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json
}

function Write-VpsHotspotJsonFile {
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)]$Value
    )

    $dir = Split-Path -Parent $Path
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    $json = $Value | ConvertTo-Json -Depth 10
    [IO.File]::WriteAllText($Path, $json, [Text.UTF8Encoding]::new($false))
}

# 严格模式安全地读取 PSCustomObject 的属性；不存在时返回默认值
function Get-VpsHotspotProperty {
    param(
        [AllowNull()]$Object,
        [Parameter(Mandatory)][string]$Name,
        $Default = $null
    )

    if ($null -eq $Object) {
        return $Default
    }
    $prop = $Object.PSObject.Properties[$Name]
    if ($null -eq $prop) {
        return $Default
    }
    return $prop.Value
}

function Test-VpsHotspotEgress {
    [CmdletBinding()]
    param(
        [AllowNull()]
        [AllowEmptyString()]
        [string]$Actual,
        [Parameter(Mandatory)]
        [string]$Expected
    )

    return ($Actual -ceq $Expected -and $Actual -match '^(?:\d{1,3}\.){3}\d{1,3}$')
}

# 会话模式策略：进入 TUN 的流量一律走隧道；隧道不可用 = 停止，绝不回退宽带
function Get-VpsHotspotSessionDecision {
    param([Parameter(Mandatory)][bool]$TunnelUp)

    if (-not $TunnelUp) {
        return 'Stop'
    }
    return 'WireGuard'
}

function Get-VpsHotspotSessionMonitorAction {
    param(
        [Parameter(Mandatory)][bool]$CoreRunning,
        [Parameter(Mandatory)][bool]$EgressValid,
        [bool]$HotspotActive = $true
    )

    if ($CoreRunning -and $EgressValid -and $HotspotActive) {
        return 'Continue'
    }
    return 'Stop'
}

function Test-VpsHotspotIpv4 {
    param([AllowNull()][string]$Text)

    if ([string]::IsNullOrWhiteSpace($Text)) {
        return $false
    }
    $ip = $null
    if (-not [Net.IPAddress]::TryParse($Text, [ref]$ip)) {
        return $false
    }
    return ($ip.AddressFamily -eq [Net.Sockets.AddressFamily]::InterNetwork)
}

function Test-VpsHotspotWireGuardKey {
    param([AllowNull()][string]$Key)

    if ([string]::IsNullOrWhiteSpace($Key)) {
        return $false
    }
    try {
        $bytes = [Convert]::FromBase64String($Key.Trim())
        return ($bytes.Length -eq 32)
    }
    catch {
        return $false
    }
}

# "10.66.66.2/32" -> "10.66.66.2"；无前缀时原样返回（须是合法 IPv4）
function Split-VpsHotspotAddress {
    param([AllowNull()][string]$CidrText)

    $ip = $CidrText
    if ($ip -match '/') {
        $ip = ($ip -split '/')[0]
    }
    if (-not (Test-VpsHotspotIpv4 -Text $ip)) {
        throw "隧道地址不是合法的 IPv4：[$CidrText]"
    }
    return $ip
}

# ---------------------------------------------------------------------------
# 配置读取与校验
# ---------------------------------------------------------------------------
function Read-VpsHotspotConfig {
    return Read-VpsHotspotJsonFile -Path $script:ConfigPath
}

function Get-VpsHotspotDefaultConfig {
    return [PSCustomObject]@{
        hotspot  = [PSCustomObject]@{ ssid = ''; password = '' }
        wireguard = [PSCustomObject]@{
            server = ''
            port = 51820
            serverPublicKey = ''
            clientPrivateKey = ''
            clientAddress = '10.66.66.2/32'
            dns = @('1.1.1.1', '8.8.8.8')
            mtu = 1420
            keepalive = 25
            interfaceName = ''
        }
        egress = [PSCustomObject]@{ expectedIpv4 = ''; probeUrl = 'https://api.ipify.org' }
        advanced = [PSCustomObject]@{
            hotspotGateway = '192.168.137.1'
            hotspotCidr = '192.168.137.0/24'
            tun = [PSCustomObject]@{ address = '198.18.0.1/30'; alias = 'VPS-Hotspot-V2-TUN' }
            ports = [PSCustomObject]@{ mixed = 17898; dns = 15354 }
            coreVersion = '1.19.35'
            coreMirrors = @(
                'https://github.com/MetaCubeX/mihomo/releases/download/v{version}/mihomo-windows-amd64-v{version}.zip',
                'https://gh-proxy.com/https://github.com/MetaCubeX/mihomo/releases/download/v{version}/mihomo-windows-amd64-v{version}.zip'
            )
            ipv6Hardening = $true
        }
    }
}

# 把用户配置与默认值合并，得到全部字段都确定的“生效配置”
function Resolve-VpsHotspotConfig {
    param([Parameter(Mandatory)]$Config)

    $d = Get-VpsHotspotDefaultConfig
    $h  = Get-VpsHotspotProperty $Config 'hotspot'  $d.hotspot
    $wg = Get-VpsHotspotProperty $Config 'wireguard' $d.wireguard
    $eg = Get-VpsHotspotProperty $Config 'egress'   $d.egress
    $ad = Get-VpsHotspotProperty $Config 'advanced' $d.advanced

    $tun    = Get-VpsHotspotProperty $ad 'tun'    $d.advanced.tun
    $ports  = Get-VpsHotspotProperty $ad 'ports'  $d.advanced.ports

    $dnsList = @(Get-VpsHotspotProperty $wg 'dns' $d.wireguard.dns)
    if ($dnsList.Count -eq 0) { $dnsList = @('1.1.1.1', '8.8.8.8') }

    $mirrors = @(Get-VpsHotspotProperty $ad 'coreMirrors' $d.advanced.coreMirrors)
    if ($mirrors.Count -eq 0) { $mirrors = @('https://github.com/MetaCubeX/mihomo/releases/download/v{version}/mihomo-windows-amd64-v{version}.zip') }

    $clientAddressText = [string](Get-VpsHotspotProperty $wg 'clientAddress' $d.wireguard.clientAddress)
    $clientAddressIp = Split-VpsHotspotAddress -CidrText $clientAddressText

    return [PSCustomObject]@{
        HotspotSsid     = [string](Get-VpsHotspotProperty $h 'ssid' '')
        HotspotPassword = [string](Get-VpsHotspotProperty $h 'password' '')
        Server          = [string](Get-VpsHotspotProperty $wg 'server' '')
        Port            = [int](Get-VpsHotspotProperty $wg 'port' 51820)
        ServerPublicKey = [string](Get-VpsHotspotProperty $wg 'serverPublicKey' '')
        ClientPrivateKey = [string](Get-VpsHotspotProperty $wg 'clientPrivateKey' '')
        ClientAddressIp = $clientAddressIp
        DnsList         = @($dnsList | ForEach-Object { [string]$_ })
        Mtu             = [int](Get-VpsHotspotProperty $wg 'mtu' 1420)
        Keepalive       = [int](Get-VpsHotspotProperty $wg 'keepalive' 25)
        InterfaceName   = [string](Get-VpsHotspotProperty $wg 'interfaceName' '')
        ExpectedIpv4    = [string](Get-VpsHotspotProperty $eg 'expectedIpv4' '')
        ProbeUrl        = [string](Get-VpsHotspotProperty $eg 'probeUrl' 'https://api.ipify.org')
        HotspotGateway  = [string](Get-VpsHotspotProperty $ad 'hotspotGateway' '192.168.137.1')
        HotspotCidr     = [string](Get-VpsHotspotProperty $ad 'hotspotCidr' '192.168.137.0/24')
        TunAlias        = [string](Get-VpsHotspotProperty $tun 'alias' 'VPS-Hotspot-V2-TUN')
        TunAddress      = [string](Get-VpsHotspotProperty $tun 'address' '198.18.0.1/30')
        MixedPort       = [int](Get-VpsHotspotProperty $ports 'mixed' 17898)
        DnsPort         = [int](Get-VpsHotspotProperty $ports 'dns' 15354)
        CoreVersion     = [string](Get-VpsHotspotProperty $ad 'coreVersion' '1.19.35')
        CoreMirrors     = @($mirrors | ForEach-Object { [string]$_ })
        Ipv6Hardening   = [bool](Get-VpsHotspotProperty $ad 'ipv6Hardening' $true)
    }
}

function Assert-VpsHotspotConfigValid {
    param([Parameter(Mandatory)]$Config)

    if ([string]::IsNullOrWhiteSpace($Config.HotspotSsid)) {
        throw '配置不完整：热点名称（SSID）不能为空。请在设置窗口中填写。'
    }
    if ([string]::IsNullOrWhiteSpace($Config.HotspotPassword) -or $Config.HotspotPassword.Length -lt 8) {
        throw '配置不完整：热点密码至少 8 位。请在设置窗口中填写。'
    }
    if ([string]::IsNullOrWhiteSpace($Config.Server)) {
        throw '配置不完整：VPS 服务器地址不能为空。请在设置窗口中填写。'
    }
    if (-not (Test-VpsHotspotWireGuardKey -Key $Config.ServerPublicKey)) {
        throw '配置不完整：服务器公钥格式不正确（应为 32 字节的 base64，共 44 字符）。请在设置窗口中检查。'
    }
    if (-not (Test-VpsHotspotWireGuardKey -Key $Config.ClientPrivateKey)) {
        throw '配置不完整：客户端私钥格式不正确（应为 32 字节的 base64，共 44 字符）。请在设置窗口中检查。'
    }
    if (-not (Test-VpsHotspotIpv4 -Text $Config.ExpectedIpv4)) {
        throw '配置不完整：期望出口 IP 不是合法的 IPv4 地址。请在设置窗口中检查。'
    }
    if ($Config.Port -lt 1 -or $Config.Port -gt 65535 -or $Config.MixedPort -lt 1 -or $Config.MixedPort -gt 65535 -or $Config.DnsPort -lt 1 -or $Config.DnsPort -gt 65535) {
        throw '配置不完整：端口号必须在 1~65535 之间。请在设置窗口中检查。'
    }
    if (-not (Test-VpsHotspotIpv4 -Text $Config.HotspotGateway)) {
        throw '配置不完整：热点网关不是合法的 IPv4 地址。请在设置窗口高级页中检查。'
    }
    return $true
}

# ---------------------------------------------------------------------------
# 服务器地址解析（域名 -> 系统 DNS 解析出 IPv4；IP 直通）
# ---------------------------------------------------------------------------
function Resolve-VpsHotspotEndpoint {
    param([Parameter(Mandatory)][string]$Server)

    $ip = $null
    if ([Net.IPAddress]::TryParse($Server, [ref]$ip)) {
        if ($ip.AddressFamily -eq [Net.Sockets.AddressFamily]::InterNetwork) {
            return $Server
        }
        throw "WireGuard 服务器地址不支持 IPv6 字面量：[$Server]。请填写 IPv4 地址或域名。"
    }

    $records = @(Resolve-DnsName -Name $Server -Type A -ErrorAction Stop)
    $addresses = @($records | Where-Object { $null -ne $_.IPAddress } | ForEach-Object { [string]$_.IPAddress })
    if ($addresses.Count -eq 0) {
        throw "无法把服务器域名解析为 IPv4：[$Server]。请检查域名拼写，或直接填写 VPS 的 IPv4 地址。"
    }
    return $addresses[0]
}

# ---------------------------------------------------------------------------
# mihomo 核心下载与安装
# ---------------------------------------------------------------------------
function Test-VpsHotspotCorePartFileUsable {
    param(
        [Parameter(Mandatory)][bool]$ZipExists,
        [AllowNull()][string]$StoredVersion,
        [Parameter(Mandatory)][string]$Version
    )
    # 无残留文件：无需续传，直接下载
    if (-not $ZipExists) {
        return $true
    }
    # 有残留但缺少版本标记：无法确认归属，丢弃
    if ([string]::IsNullOrWhiteSpace($StoredVersion)) {
        return $false
    }
    # 版本一致才允许续传
    return ($StoredVersion -ceq $Version)
}

function Install-VpsHotspotCore {
    param(
        [Parameter(Mandatory)][string]$CoreDir,
        [Parameter(Mandatory)][string]$Version,
        [Parameter(Mandatory)][string[]]$Mirrors,
        [string]$TargetExeName = 'mihomo.exe'
    )

    $target = Join-Path $CoreDir $TargetExeName
    if (Test-Path -LiteralPath $target) {
        return [PSCustomObject]@{ Downloaded = $false; Path = $target }
    }

    New-Item -ItemType Directory -Force -Path $CoreDir | Out-Null
    # 固定临时目录：下载中断后，下次部署可从断点续传
    $tempDir = Join-Path $env:TEMP 'vps-hotspot-v2-core-download'
    New-Item -ItemType Directory -Force -Path $tempDir | Out-Null
    $zipPath = Join-Path $tempDir 'core.zip'
    $versionPath = Join-Path $tempDir 'version.txt'
    $curl = Join-Path $env:SystemRoot 'System32\curl.exe'

    # 版本不匹配的残留部分文件直接丢弃（不能跨版本续传）
    $storedVersion = $null
    if (Test-Path -LiteralPath $versionPath) {
        $storedVersion = [string][IO.File]::ReadAllText($versionPath).Trim()
    }
    if (-not (Test-VpsHotspotCorePartFileUsable -ZipExists (Test-Path -LiteralPath $zipPath) -StoredVersion $storedVersion -Version $Version)) {
        Remove-Item -LiteralPath $zipPath -Force -ErrorAction SilentlyContinue
    }
    # 记录本次下载的目标版本：即使本次中断，下次部署也能识别残留文件并续传
    [IO.File]::WriteAllText($versionPath, $Version)

    $downloaded = $false
    $lastError = ''
    foreach ($mirror in $Mirrors) {
        $url = $mirror.Replace('{version}', $Version)
        Write-Host "尝试下载核心程序：$url"
        for ($attempt = 0; $attempt -lt 2; $attempt++) {
            $curlArgs = @('-L', '--fail', '--silent', '--show-error', '--connect-timeout', '15', '--max-time', '600')
            if ((Test-Path -LiteralPath $zipPath) -and (Get-Item -LiteralPath $zipPath).Length -gt 0) {
                $curlArgs += @('-C', '-')   # 断点续传
            }
            $curlArgs += @('-o', $zipPath, $url)
            # 注意：全局 $ErrorActionPreference='Stop' 时，PowerShell 5.1 会把
            # 原生程序（curl）的 stderr 当作终止性错误直接中断脚本，
            # 因此这里局部降级为 Continue，让 curl 的报错被捕获而不是炸掉流程。
            $oldEap = $ErrorActionPreference
            $ErrorActionPreference = 'Continue'
            $curlOut = & $curl @curlArgs 2>&1
            $ErrorActionPreference = $oldEap
            $curlExit = $LASTEXITCODE
            if ($curlExit -eq 0 -and (Test-Path -LiteralPath $zipPath) -and (Get-Item -LiteralPath $zipPath).Length -gt 1000000) {
                $downloaded = $true
                break
            }
            $lastError = ($curlOut | Out-String).Trim()
            if ([string]::IsNullOrEmpty($lastError)) {
                $lastError = "exit=$curlExit"
            }
        }
        if ($downloaded) {
            break
        }
        # 所有镜像指向同一发布包（字节一致），保留部分文件，
        # 下一个镜像或下次部署继续 -C - 续传，而不是从头开始。
    }

    if (-not $downloaded) {
        throw "核心程序下载失败：$lastError。可手动下载 mihomo-windows-amd64-v$Version.zip，把其中的 exe 重命名为 mihomo.exe 后放到 [$CoreDir]，再重试。"
    }

    try {
        $extractDir = Join-Path $tempDir 'extract'
        if (Test-Path -LiteralPath $extractDir) {
            Remove-Item -LiteralPath $extractDir -Recurse -Force -ErrorAction SilentlyContinue
        }
        Expand-Archive -LiteralPath $zipPath -DestinationPath $extractDir -Force
        $inner = @(Get-ChildItem -LiteralPath $extractDir -Filter '*.exe' -File -ErrorAction Stop)
        if ($inner.Count -eq 0) {
            throw '压缩包内没有找到 exe 文件。'
        }
        Copy-Item -LiteralPath $inner[0].FullName -Destination $target -Force
        return [PSCustomObject]@{ Downloaded = $true; Path = $target }
    }
    finally {
        Remove-Item -LiteralPath $tempDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

# ---------------------------------------------------------------------------
# 运行时 mihomo.yaml 生成（会话模式三规则）
# ---------------------------------------------------------------------------
function New-VpsHotspotYaml {
    param([Parameter(Mandatory)]$Config)

    # Config 须已经过 Resolve-VpsHotspotConfig，且带 ServerResolved（IPv4）
    $serverIp = [string]$Config.ServerResolved
    if (-not (Test-VpsHotspotIpv4 -Text $serverIp)) {
        throw "内部错误：服务器解析结果不是 IPv4：[$serverIp]"
    }

    $nsLines = ($Config.DnsList | ForEach-Object { "    - $_#$script:ProxyName" }) -join "`r`n"
    $wgDnsLines = ($Config.DnsList | ForEach-Object { "      - $_" }) -join "`r`n"
    $interfaceLine = ''
    if (-not [string]::IsNullOrWhiteSpace($Config.InterfaceName)) {
        $interfaceLine = "`r`n    interface-name: $($Config.InterfaceName)"
    }

    $yaml = @"
mixed-port: __MIXED_PORT__
allow-lan: false
bind-address: 127.0.0.1
mode: rule
log-level: info
ipv6: false
unified-delay: true
tcp-concurrent: true

tun:
  enable: true
  stack: system
  device: __TUN_ALIAS__
  auto-route: true
  auto-detect-interface: true
  strict-route: true
  mtu: __MTU__
  dns-hijack:
    - any:53

dns:
  enable: true
  listen: 127.0.0.1:__DNS_PORT__
  ipv6: false
  enhanced-mode: redir-host
  default-nameserver:
    - 223.5.5.5
    - 119.29.29.29
  nameserver:
__NS_LINES__

proxies:
  - name: __PROXY_NAME__
    type: wireguard
    server: __SERVER_IP__
    port: __SERVER_PORT__
    ip: __CLIENT_IP__
    private-key: __CLIENT_PRIVATE_KEY__
    public-key: __SERVER_PUBLIC_KEY__
    allowed-ips:
      - 0.0.0.0/0
    udp: true
    persistent-keepalive: __KEEPALIVE__
    remote-dns-resolve: true__INTERFACE_LINE__
    dns:
__WG_DNS_LINES__

rules:
  - IP-CIDR,__SERVER_IP__/32,DIRECT,no-resolve
  - SRC-IP-CIDR,127.0.0.1/32,__PROXY_NAME__,no-resolve
  - MATCH,__PROXY_NAME__
"@

    $yaml = $yaml.Replace('__MIXED_PORT__', [string]$Config.MixedPort)
    $yaml = $yaml.Replace('__TUN_ALIAS__', $Config.TunAlias)
    $yaml = $yaml.Replace('__MTU__', [string]$Config.Mtu)
    $yaml = $yaml.Replace('__DNS_PORT__', [string]$Config.DnsPort)
    $yaml = $yaml.Replace('__NS_LINES__', $nsLines)
    $yaml = $yaml.Replace('__PROXY_NAME__', $script:ProxyName)
    $yaml = $yaml.Replace('__SERVER_IP__', $serverIp)
    $yaml = $yaml.Replace('__SERVER_PORT__', [string]$Config.Port)
    $yaml = $yaml.Replace('__CLIENT_IP__', $Config.ClientAddressIp)
    $yaml = $yaml.Replace('__CLIENT_PRIVATE_KEY__', $Config.ClientPrivateKey)
    $yaml = $yaml.Replace('__SERVER_PUBLIC_KEY__', $Config.ServerPublicKey)
    $yaml = $yaml.Replace('__KEEPALIVE__', [string]$Config.Keepalive)
    $yaml = $yaml.Replace('__INTERFACE_LINE__', $interfaceLine)
    $yaml = $yaml.Replace('__WG_DNS_LINES__', $wgDnsLines)

    if ($yaml -match '__[A-Z_]+__') {
        throw '内部错误：生成的配置中仍有未替换的占位符。'
    }
    return $yaml
}

function Write-VpsHotspotRuntimeYaml {
    param([Parameter(Mandatory)]$Config)

    New-Item -ItemType Directory -Force -Path $script:RuntimeDir | Out-Null
    $yaml = New-VpsHotspotYaml -Config $Config
    [IO.File]::WriteAllText($script:YamlPath, $yaml, [Text.UTF8Encoding]::new($false))
    return $script:YamlPath
}

# ---------------------------------------------------------------------------
# 核心进程（启动/存活判断/停止）
# ---------------------------------------------------------------------------
function Start-VpsHotspotCore {
    param([Parameter(Mandatory)][int]$MixedPort)

    New-Item -ItemType Directory -Force -Path $script:LogDir, $script:RuntimeDir, $script:DataDir | Out-Null
    $processParameters = @{
        FilePath = $script:CorePath
        ArgumentList = @('-d', $script:DataDir, '-f', $script:YamlPath)
        WindowStyle = 'Hidden'
        RedirectStandardOutput = $script:CoreOutLog
        RedirectStandardError = $script:CoreErrLog
        PassThru = $true
    }
    $process = Start-Process @processParameters

    try {
        Wait-VpsHotspotListener -Process $process -MixedPort $MixedPort
        return $process
    }
    catch {
        Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
        throw
    }
}

function Wait-VpsHotspotListener {
    param(
        [Parameter(Mandatory)]$Process,
        [Parameter(Mandatory)][int]$MixedPort
    )

    for ($attempt = 0; $attempt -lt 60; $attempt++) {
        if ($Process.HasExited) {
            throw "核心程序启动失败（退出码 $($Process.ExitCode)）。请查看 logs\core.stderr.log。"
        }
        $listener = Get-NetTCPConnection -State Listen -LocalPort $MixedPort -ErrorAction SilentlyContinue |
            Where-Object { $_.LocalAddress -eq '127.0.0.1' }
        if ($null -ne $listener) {
            return
        }
        Start-Sleep -Milliseconds 500
    }
    throw '核心程序未在预期时间内打开本机监听端口。请查看 logs\core.stderr.log。'
}

function Test-VpsHotspotCoreProcess {
    param($State)

    if ($null -eq $State -or $null -eq $State.CorePid) {
        return $false
    }
    $process = Get-Process -Id ([int]$State.CorePid) -ErrorAction SilentlyContinue
    if ($null -eq $process) {
        return $false
    }
    try {
        return ($process.Path -ceq $script:CorePath)
    }
    catch {
        return $false
    }
}

# 只杀“本应用核心目录”里的 mihomo.exe，绝不误伤其他 mihomo（如 Clash Verge 的核心）
function Stop-VpsHotspotCoreProcesses {
    $killed = @()
    Get-Process -Name 'mihomo' -ErrorAction SilentlyContinue |
        Where-Object {
            try { $_.Path -ceq $script:CorePath } catch { $false }
        } |
        ForEach-Object {
            Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue
            $killed += $_.Id
        }
    return @($killed)
}

function Wait-VpsHotspotTunAdapter {
    param([Parameter(Mandatory)][string]$TunAlias)

    for ($attempt = 0; $attempt -lt 30; $attempt++) {
        $tun = Get-NetAdapter -Name $TunAlias -ErrorAction SilentlyContinue
        if ($null -ne $tun) {
            return $tun
        }
        Start-Sleep -Milliseconds 500
    }
    throw "核心程序已启动，但未创建 TUN 网卡 [$TunAlias]。请查看 logs\core.stderr.log。"
}

# ---------------------------------------------------------------------------
# 出口探测
# ---------------------------------------------------------------------------
function Get-VpsHotspotObservedEgress {
    param(
        [Parameter(Mandatory)][int]$ProxyPort,
        [Parameter(Mandatory)][string]$ProbeUrl
    )

    $curl = Join-Path $env:SystemRoot 'System32\curl.exe'
    $proxy = "http://127.0.0.1:$ProxyPort"
    # 局部降级 EAP，避免 curl stderr 在 EAP=Stop 下中断脚本
    $oldEap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    $output = & $curl --proxy $proxy --noproxy '' --silent --show-error --fail --connect-timeout 8 --max-time 20 $ProbeUrl 2>$null
    $ErrorActionPreference = $oldEap
    if ($LASTEXITCODE -ne 0) {
        return $null
    }
    return ([string]$output).Trim()
}

function Get-VpsHotspotDirectEgress {
    $curl = Join-Path $env:SystemRoot 'System32\curl.exe'
    # 局部降级 EAP，避免 curl stderr 在 EAP=Stop 下中断脚本
    $oldEap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    $output = & $curl --noproxy '*' --silent --show-error --fail --connect-timeout 8 --max-time 20 'https://api.ip.sb/ip' 2>$null
    $ErrorActionPreference = $oldEap
    if ($LASTEXITCODE -ne 0) {
        return $null
    }
    return ([string]$output).Trim()
}

# ---------------------------------------------------------------------------
# Windows 移动热点（WinRT）
# ---------------------------------------------------------------------------
function Select-VpsHotspotProfile {
    param(
        [AllowNull()]$InternetProfile,
        [Parameter(Mandatory)]$Profiles
    )

    if ($null -ne $InternetProfile -and $InternetProfile.IsWlanConnectionProfile -and $InternetProfile.GetNetworkConnectivityLevel() -ne 'None') {
        return $InternetProfile
    }
    return $Profiles |
        Where-Object { $_.IsWlanConnectionProfile -and $_.GetNetworkConnectivityLevel() -ne 'None' } |
        Select-Object -First 1
}

function Get-VpsHotspotManager {
    [void][Windows.Networking.Connectivity.NetworkInformation, Windows.Networking.Connectivity, ContentType = WindowsRuntime]
    [void][Windows.Networking.NetworkOperators.NetworkOperatorTetheringManager, Windows.Networking.NetworkOperators, ContentType = WindowsRuntime]

    $internetProfile = [Windows.Networking.Connectivity.NetworkInformation]::GetInternetConnectionProfile()
    $profiles = [Windows.Networking.Connectivity.NetworkInformation]::GetConnectionProfiles()
    $profile = Select-VpsHotspotProfile -InternetProfile $internetProfile -Profiles $profiles
    if ($null -eq $profile) {
        throw '没有找到已连接的 Wi-Fi 网络。请先让电脑连接任意一个 Wi-Fi（电脑通过网线上网时，Wi-Fi 网卡也需处于可用状态）。'
    }
    return [Windows.Networking.NetworkOperators.NetworkOperatorTetheringManager]::CreateFromConnectionProfile($profile)
}

function Get-VpsHotspotTunManager {
    param([Parameter(Mandatory)][string]$TunAlias)

    [void][Windows.Networking.Connectivity.NetworkInformation, Windows.Networking.Connectivity, ContentType = WindowsRuntime]
    [void][Windows.Networking.NetworkOperators.NetworkOperatorTetheringManager, Windows.Networking.NetworkOperators, ContentType = WindowsRuntime]

    $tun = Get-NetAdapter -Name $TunAlias -ErrorAction Stop
    $profiles = [Windows.Networking.Connectivity.NetworkInformation]::GetConnectionProfiles()
    $matches = @($profiles | Where-Object {
        $null -ne $_.NetworkAdapter -and $_.NetworkAdapter.NetworkAdapterId -eq $tun.InterfaceGuid
    })
    if ($matches.Count -ne 1) {
        throw "应为 TUN 网卡 [$TunAlias] 找到恰好一个连接配置文件，实际 $($matches.Count) 个。"
    }
    return [Windows.Networking.NetworkOperators.NetworkOperatorTetheringManager]::CreateFromConnectionProfile($matches[0])
}

function Wait-VpsHotspotWinRt {
    param(
        [Parameter(Mandatory)]$Operation,
        [Parameter(Mandatory)][Type]$ResultType,
        [int]$TimeoutMilliseconds = 30000
    )

    $method = [System.WindowsRuntimeSystemExtensions].GetMethods() |
        Where-Object {
            $_.Name -eq 'AsTask' -and
            $_.IsGenericMethodDefinition -and
            $_.GetParameters().Count -eq 1 -and
            $_.GetParameters()[0].ParameterType.Name -like 'IAsyncOperation*'
        } |
        Select-Object -First 1

    if ($null -eq $method) {
        throw '无法找到 WinRT 异步等待方法。'
    }
    $task = $method.MakeGenericMethod($ResultType).Invoke($null, @($Operation))
    if (-not $task.Wait($TimeoutMilliseconds)) {
        throw 'Windows 移动热点操作超时。'
    }
    return $task.Result
}

function Get-VpsHotspotActive {
    param([switch]$Strict)

    try {
        $manager = Get-VpsHotspotManager
        return ([int]$manager.TetheringOperationalState -eq 1)
    }
    catch {
        if ($PSBoundParameters.ContainsKey('Strict')) {
            throw
        }
        return $false
    }
}

function Set-VpsHotspotAccessPointConfig {
    param(
        [Parameter(Mandatory)]$Manager,
        [Parameter(Mandatory)][string]$Ssid,
        [Parameter(Mandatory)][string]$Password
    )

    [void][Windows.Networking.NetworkOperators.NetworkOperatorTetheringAccessPointConfiguration, Windows.Networking.NetworkOperators, ContentType = WindowsRuntime]
    $apConfig = [Windows.Networking.NetworkOperators.NetworkOperatorTetheringAccessPointConfiguration]::new()
    $apConfig.Ssid = $Ssid
    $apConfig.Passphrase = $Password
    $operation = $Manager.ConfigureAccessPointAsync($apConfig)
    $resultType = [Windows.Networking.NetworkOperators.NetworkOperatorTetheringOperationResult, Windows.Networking.NetworkOperators, ContentType = WindowsRuntime]
    $result = Wait-VpsHotspotWinRt -Operation $operation -ResultType $resultType
    if ([int]$result.Status -ne 0) {
        throw "写入热点名称/密码失败（状态 $([int]$result.Status)）。请确认 Wi-Fi 网卡可用。"
    }
}

function Start-VpsHotspotAccessPoint {
    param([Parameter(Mandatory)][string]$TunAlias)

    $manager = Get-VpsHotspotTunManager -TunAlias $TunAlias
    $operation = $manager.StartTetheringAsync()
    $resultType = [Windows.Networking.NetworkOperators.NetworkOperatorTetheringOperationResult, Windows.Networking.NetworkOperators, ContentType = WindowsRuntime]
    $result = Wait-VpsHotspotWinRt -Operation $operation -ResultType $resultType
    if ([int]$result.Status -ne 0) {
        throw "Windows 无法启动移动热点（状态 $([int]$result.Status)）。"
    }
}

function Stop-VpsHotspotAccessPoint {
    try {
        $manager = Get-VpsHotspotManager
        if ([int]$manager.TetheringOperationalState -ne 1) {
            return
        }
        $operation = $manager.StopTetheringAsync()
        $resultType = [Windows.Networking.NetworkOperators.NetworkOperatorTetheringOperationResult, Windows.Networking.NetworkOperators, ContentType = WindowsRuntime]
        $result = Wait-VpsHotspotWinRt -Operation $operation -ResultType $resultType
        if ([int]$result.Status -ne 0) {
            throw "Windows 无法停止移动热点（状态 $([int]$result.Status)）。"
        }
    }
    catch {
        throw "停止 Windows 移动热点失败：$($_.Exception.Message)"
    }
}

# ---------------------------------------------------------------------------
# ICS（Internet 连接共享）状态与清理
# ---------------------------------------------------------------------------
function Get-VpsHotspotIcsState {
    $manager = New-Object -ComObject HNetCfg.HNetShare
    $connections = @($manager.EnumEveryConnection)
    $results = foreach ($connection in $connections) {
        $properties = $manager.NetConnectionProps.Invoke($connection)
        $configuration = $manager.INetSharingConfigurationForINetConnection.Invoke($connection)
        [PSCustomObject]@{
            Guid = [string]$properties.Guid
            Name = [string]$properties.Name
            SharingEnabled = [bool]$configuration.SharingEnabled
            SharingType = if ($configuration.SharingEnabled) { [int]$configuration.SharingConnectionType } else { -1 }
        }
    }
    return @($results)
}

function Select-VpsHotspotPrivateAdapter {
    param([Parameter(Mandatory)]$Adapters)

    $candidates = @($Adapters | Where-Object {
        $_.InterfaceDescription -like 'Microsoft Wi-Fi Direct Virtual Adapter*' -and $_.Status -eq 'Up'
    })
    if ($candidates.Count -eq 0) {
        return $null
    }
    if ($candidates.Count -ne 1) {
        throw "应有恰好一个活动的 Wi-Fi Direct 虚拟网卡，实际 $($candidates.Count) 个。"
    }
    return $candidates[0]
}

function Test-VpsHotspotSessionIcsState {
    param(
        [AllowNull()]$SharingStates,
        [Parameter(Mandatory)][string]$HotspotAdapterName
    )

    foreach ($sharing in @($SharingStates)) {
        if ($null -eq $sharing) {
            continue
        }
        if ([int]$sharing.SharingType -ne 1 -or [string]$sharing.Name -cne $HotspotAdapterName) {
            return $false
        }
    }
    return $true
}

function Disable-VpsHotspotSessionIcs {
    param([Parameter(Mandatory)][string]$HotspotAdapterName)

    $activeSharing = @(Get-VpsHotspotIcsState | Where-Object { $_.SharingEnabled })
    if (-not (Test-VpsHotspotSessionIcsState -SharingStates $activeSharing -HotspotAdapterName $HotspotAdapterName)) {
        $sharingSummary = ($activeSharing | ForEach-Object { "$($_.Name):$($_.SharingType)" }) -join ', '
        throw "检测到预期之外的 ICS 共享状态，拒绝改动。当前共享：$sharingSummary"
    }
    if ($activeSharing.Count -eq 0) {
        return
    }

    $manager = New-Object -ComObject HNetCfg.HNetShare
    $connections = @($manager.EnumEveryConnection)
    foreach ($sharing in $activeSharing) {
        $connection = @($connections | Where-Object {
            [string]($manager.NetConnectionProps.Invoke($_).Name) -ceq [string]$sharing.Name
        }) | Select-Object -First 1
        if ($null -eq $connection) {
            throw "找不到会话创建的 ICS 连接：$($sharing.Name)"
        }
        $manager.INetSharingConfigurationForINetConnection.Invoke($connection).DisableSharing()
    }

    Start-Sleep -Seconds 1
    $remaining = @(Get-VpsHotspotIcsState | Where-Object { $_.SharingEnabled })
    if ($remaining.Count -ne 0) {
        throw '会话创建的 ICS 共享未能关闭。'
    }
    if (-not (Get-VpsHotspotActive -Strict)) {
        throw '关闭会话 ICS 后移动热点停止，无法继续。'
    }
}

# ---------------------------------------------------------------------------
# 热点网卡定位（192.168.137.1 轮询 + Wi-Fi Direct 虚拟网卡兜底）
# ---------------------------------------------------------------------------
function Get-VpsHotspotAdapter {
    param([Parameter(Mandatory)][string]$GatewayIp)

    for ($attempt = 0; $attempt -lt 30; $attempt++) {
        $address = Get-NetIPAddress -AddressFamily IPv4 -IPAddress $GatewayIp -ErrorAction SilentlyContinue |
            Select-Object -First 1
        if ($null -ne $address) {
            $adapter = Get-NetAdapter -IncludeHidden -ErrorAction SilentlyContinue |
                Where-Object { [int]$_.ifIndex -eq [int]$address.InterfaceIndex } |
                Select-Object -First 1
            if ($null -ne $adapter -and $adapter.Status -eq 'Up') {
                return $adapter
            }
        }
        Start-Sleep -Milliseconds 500
    }

    $adapters = @(Get-NetAdapter -IncludeHidden -ErrorAction Stop)
    $adapter = Select-VpsHotspotPrivateAdapter -Adapters $adapters
    if ($null -eq $adapter) {
        throw "移动热点已开启，但找不到 [$GatewayIp] 对应的 Wi-Fi Direct 网卡。"
    }
    return $adapter
}

# ---------------------------------------------------------------------------
# IPv4 转发（TUN 与热点网卡）
# ---------------------------------------------------------------------------
function Get-VpsHotspotForwardingSnapshot {
    param(
        [Parameter(Mandatory)]$TunAdapter,
        [Parameter(Mandatory)]$HotspotAdapter
    )

    $states = @()
    foreach ($entry in @(
        [PSCustomObject]@{ Role = 'Tun'; Adapter = $TunAdapter },
        [PSCustomObject]@{ Role = 'Hotspot'; Adapter = $HotspotAdapter }
    )) {
        $interface = Get-NetIPInterface -InterfaceIndex ([int]$entry.Adapter.ifIndex) -AddressFamily IPv4 -ErrorAction Stop
        $states += [PSCustomObject]@{
            Role = $entry.Role
            InterfaceAlias = [string]$entry.Adapter.Name
            InterfaceIndex = [int]$entry.Adapter.ifIndex
            OriginalForwarding = [string]$interface.Forwarding
        }
    }
    return @($states)
}

function Enable-VpsHotspotForwarding {
    param([Parameter(Mandatory)]$ForwardingState)

    foreach ($saved in @($ForwardingState)) {
        Set-NetIPInterface -InterfaceIndex ([int]$saved.InterfaceIndex) -AddressFamily IPv4 -Forwarding Enabled -ErrorAction Stop
    }
    foreach ($saved in @($ForwardingState)) {
        $current = Get-NetIPInterface -InterfaceIndex ([int]$saved.InterfaceIndex) -AddressFamily IPv4 -ErrorAction Stop
        if ([string]$current.Forwarding -ne 'Enabled') {
            throw "网卡 [$($saved.InterfaceAlias)] 的 IPv4 转发启用失败。"
        }
    }
}

function Restore-VpsHotspotForwarding {
    param($ForwardingState)

    foreach ($saved in @($ForwardingState)) {
        if ($null -eq $saved) {
            continue
        }
        $adapter = Get-NetAdapter -IncludeHidden -ErrorAction SilentlyContinue |
            Where-Object { [int]$_.ifIndex -eq [int]$saved.InterfaceIndex } |
            Select-Object -First 1
        if ($null -eq $adapter) {
            continue
        }
        Set-NetIPInterface -InterfaceIndex ([int]$saved.InterfaceIndex) -AddressFamily IPv4 -Forwarding ([string]$saved.OriginalForwarding) -ErrorAction Stop
    }
}

# ---------------------------------------------------------------------------
# IPv6 加固：会话期间禁用热点网卡的 IPv6，防止本地公网 IPv6 绕行泄漏
# ---------------------------------------------------------------------------
function Get-VpsHotspotIpv6Binding {
    param([Parameter(Mandatory)]$Adapter)

    $binding = Get-NetAdapterBinding -Name ([string]$Adapter.Name) -ComponentID 'ms_tcpip6' -ErrorAction SilentlyContinue |
        Select-Object -First 1
    if ($null -eq $binding) {
        return $null
    }
    return [PSCustomObject]@{
        AdapterName = [string]$Adapter.Name
        ComponentId = 'ms_tcpip6'
        OriginalEnabled = [bool]$binding.Enabled
    }
}

function Set-VpsHotspotIpv6Binding {
    param(
        [Parameter(Mandatory)]$Adapter,
        [Parameter(Mandatory)][bool]$Enabled
    )

    Set-NetAdapterBinding -Name ([string]$Adapter.Name) -ComponentID 'ms_tcpip6' -Enabled $Enabled -ErrorAction Stop
}

function Restore-VpsHotspotIpv6Bindings {
    param($Ipv6Bindings)

    foreach ($saved in @($Ipv6Bindings)) {
        if ($null -eq $saved) {
            continue
        }
        $adapter = Get-NetAdapter -IncludeHidden -ErrorAction SilentlyContinue |
            Where-Object { [string]$_.Name -ceq [string]$saved.AdapterName } |
            Select-Object -First 1
        if ($null -eq $adapter) {
            continue
        }
        Set-NetAdapterBinding -Name ([string]$adapter.Name) -ComponentID 'ms_tcpip6' -Enabled ([bool]$saved.OriginalEnabled) -ErrorAction Stop
    }
}

# ---------------------------------------------------------------------------
# fail-close 防火墙（热点网段禁止从物理网卡出站）
# ---------------------------------------------------------------------------
function Install-VpsHotspotFailCloseFirewall {
    param([Parameter(Mandatory)][string]$HotspotCidr)

    Remove-VpsHotspotFailCloseFirewall
    $aliases = @(Get-NetAdapter -Physical -ErrorAction Stop | Select-Object -ExpandProperty Name -Unique)
    if ($aliases.Count -eq 0) {
        throw '没有找到物理网卡，无法安装 fail-close 防火墙规则。'
    }

    $firewallParameters = @{
        Group = $script:FirewallGroup
        DisplayName = 'VPS Hotspot V2 - block physical fallback'
        Description = '阻止移动热点流量从物理网卡绕行。仅卸载时移除。'
        Direction = 'Outbound'
        Action = 'Block'
        Enabled = 'True'
        Profile = 'Any'
        LocalAddress = $HotspotCidr
        InterfaceAlias = $aliases
    }
    New-NetFirewallRule @firewallParameters | Out-Null
}

function Remove-VpsHotspotFailCloseFirewall {
    Get-NetFirewallRule -Group $script:FirewallGroup -ErrorAction SilentlyContinue |
        Remove-NetFirewallRule -ErrorAction SilentlyContinue
}

# ---------------------------------------------------------------------------
# 端点主机路由（服务器 /32 走物理网关直连，保证隧道握手不被 TUN 截走）
# ---------------------------------------------------------------------------
function Install-VpsHotspotEndpointRoute {
    param([Parameter(Mandatory)][string]$EndpointIp)

    $prefix = "$EndpointIp/32"
    $existing = @(Get-NetRoute -AddressFamily IPv4 -DestinationPrefix $prefix -PolicyStore ActiveStore -ErrorAction SilentlyContinue)
    if ($existing.Count -gt 0) {
        $usable = @($existing | Where-Object { $_.NextHop -ne '0.0.0.0' })
        if ($usable.Count -eq 0) {
            throw "已存在到 [$prefix] 的路由但没有物理网关，请先清理该路由。"
        }
        return [PSCustomObject]@{
            Added = $false
            DestinationPrefix = $prefix
            InterfaceIndex = [int]$usable[0].InterfaceIndex
            NextHop = $usable[0].NextHop
        }
    }

    $defaultRoute = Get-NetRoute -AddressFamily IPv4 -DestinationPrefix '0.0.0.0/0' -PolicyStore ActiveStore -ErrorAction SilentlyContinue |
        Where-Object { $_.NextHop -ne '0.0.0.0' } |
        Sort-Object RouteMetric, InterfaceMetric |
        Select-Object -First 1
    if ($null -eq $defaultRoute) {
        throw '没有找到活动默认网关，无法安装端点路由。请确认电脑已联网。'
    }

    New-NetRoute -AddressFamily IPv4 -DestinationPrefix $prefix -InterfaceIndex $defaultRoute.InterfaceIndex -NextHop $defaultRoute.NextHop -RouteMetric 0 -PolicyStore ActiveStore -Confirm:$false -ErrorAction Stop | Out-Null
    return [PSCustomObject]@{
        Added = $true
        DestinationPrefix = $prefix
        InterfaceIndex = [int]$defaultRoute.InterfaceIndex
        NextHop = $defaultRoute.NextHop
    }
}

function Remove-VpsHotspotEndpointRoute {
    param($RouteState)

    if ($null -eq $RouteState -or -not $RouteState.Added) {
        return
    }
    Get-NetRoute -AddressFamily IPv4 -DestinationPrefix $RouteState.DestinationPrefix -InterfaceIndex ([int]$RouteState.InterfaceIndex) -PolicyStore ActiveStore -ErrorAction SilentlyContinue |
        Where-Object { $_.NextHop -eq $RouteState.NextHop } |
        Remove-NetRoute -Confirm:$false -ErrorAction Stop
}

# ---------------------------------------------------------------------------
# 动作：一键部署
# ---------------------------------------------------------------------------
function Invoke-VpsHotspotDeploy {
    Assert-VpsHotspotAdministrator

    $config = Read-VpsHotspotConfig
    if ($null -eq $config) {
        throw '还没有配置文件（config.json）。请先在设置窗口填写参数并保存，再执行一键部署。'
    }
    $cfg = Resolve-VpsHotspotConfig -Config $config
    Assert-VpsHotspotConfigValid -Config $cfg | Out-Null

    New-Item -ItemType Directory -Force -Path $script:CoreDir, $script:RuntimeDir, $script:DataDir, $script:StateDir, $script:LogDir | Out-Null
    $items = @()

    # 1. Wi-Fi 硬件检查
    $wifi = @(Get-NetAdapter -IncludeHidden -ErrorAction SilentlyContinue |
        Where-Object { $_.InterfaceDescription -match 'Wi-?Fi|Wireless|802\.11' })
    if ($wifi.Count -eq 0) {
        throw '未检测到 Wi-Fi 网卡。Windows 移动热点需要 Wi-Fi 硬件，本机无法运行本程序。'
    }
    $items += [PSCustomObject]@{ Step = 'WiFiAdapter'; Ok = $true; Message = "检测到 $($wifi.Count) 个 Wi-Fi 相关网卡" }

    # 2. 核心程序（缺失时按镜像列表下载）
    if (-not (Test-Path -LiteralPath $script:CorePath)) {
        Write-Host '核心程序缺失，开始下载 mihomo 核心（约 60 MB）...'
        $coreInfo = Install-VpsHotspotCore -CoreDir $script:CoreDir -Version $cfg.CoreVersion -Mirrors $cfg.CoreMirrors
        $items += [PSCustomObject]@{ Step = 'CoreDownload'; Ok = $true; Message = "已安装核心程序：$($coreInfo.Path)" }
    }
    else {
        $items += [PSCustomObject]@{ Step = 'CoreDownload'; Ok = $true; Message = '核心程序已存在' }
    }

    # 3. 核心版本自检
    $versionOutput = (& $script:CorePath -v 2>&1 | Out-String).Trim()
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($versionOutput)) {
        throw '核心程序无法运行（-v 自检失败）。请删除 core 目录后重新部署。'
    }
    $items += [PSCustomObject]@{ Step = 'CoreVersion'; Ok = $true; Message = $versionOutput }

    # 4. 生成运行时配置
    $endpointIp = Resolve-VpsHotspotEndpoint -Server $cfg.Server
    $cfg | Add-Member -NotePropertyName ServerResolved -NotePropertyValue $endpointIp -Force
    $yamlPath = Write-VpsHotspotRuntimeYaml -Config $cfg
    $items += [PSCustomObject]@{ Step = 'RuntimeYaml'; Ok = $true; Message = "已生成运行时配置：$yamlPath" }

    # 5. 写入热点名称/密码（失败仅告警，不影响部署完成）
    try {
        $manager = Get-VpsHotspotManager
        Set-VpsHotspotAccessPointConfig -Manager $manager -Ssid $cfg.HotspotSsid -Password $cfg.HotspotPassword
        $items += [PSCustomObject]@{ Step = 'AccessPoint'; Ok = $true; Message = "已写入热点名称 [$($cfg.HotspotSsid)] 与密码" }
    }
    catch {
        $items += [PSCustomObject]@{ Step = 'AccessPoint'; Ok = $false; Message = "热点设置写入失败（$($_.Exception.Message)）。开启会话时会重试。" }
    }

    $result = [PSCustomObject]@{
        Status = 'Ready'
        Items = @($items)
        FinishedAt = [DateTimeOffset]::Now.ToString('o')
    }
    Write-VpsHotspotJsonFile -Path $script:DeployPath -Value $result
    Write-Host '一键部署完成。' -ForegroundColor Green
    foreach ($item in $items) {
        $mark = if ($item.Ok) { '[OK]' } else { '[警告]' }
        Write-Host "  $mark $($item.Message)"
    }
    return $result
}

# ---------------------------------------------------------------------------
# 动作：会话开启
# ---------------------------------------------------------------------------
function Invoke-VpsHotspotSessionStart {
    Assert-VpsHotspotAdministrator

    $config = Read-VpsHotspotConfig
    if ($null -eq $config) {
        throw '还没有配置文件（config.json）。请先在设置窗口填写参数并保存。'
    }
    $cfg = Resolve-VpsHotspotConfig -Config $config
    Assert-VpsHotspotConfigValid -Config $cfg | Out-Null

    if (Test-Path -LiteralPath $script:StatePath) {
        throw '会话状态文件已存在。请先点击「关闭热点」再开启。'
    }
    if (-not (Test-Path -LiteralPath $script:CorePath)) {
        throw '未找到核心程序。请先执行「一键部署」完成下载。'
    }

    foreach ($port in @($cfg.MixedPort, $cfg.DnsPort)) {
        $listeners = @(Get-NetTCPConnection -State Listen -LocalPort $port -ErrorAction SilentlyContinue)
        if ($listeners.Count -gt 0) {
            throw "端口 $port 已被其他程序占用。请关闭占用程序后重试。"
        }
    }

    # 热点可用性预检（需要可用的 Wi-Fi）
    try { $null = Get-VpsHotspotManager }
    catch { throw "无法使用 Windows 移动热点：$($_.Exception.Message)" }

    # 会话前不允许存在任何 ICS 共享，避免影响其他设备
    $sharing = @(Get-VpsHotspotIcsState | Where-Object { $_.SharingEnabled })
    if ($sharing.Count -gt 0) {
        $sharingSummary = ($sharing | ForEach-Object { "$($_.Name):$($_.SharingType)" }) -join ', '
        throw "系统已启用 Internet 连接共享（ICS）：$sharingSummary。请先在 Windows「网络连接」中关闭共享，再开启会话。"
    }

    $endpointIp = Resolve-VpsHotspotEndpoint -Server $cfg.Server
    $cfg | Add-Member -NotePropertyName ServerResolved -NotePropertyValue $endpointIp -Force

    $state = $null
    try {
        # 1) 端点路由：隧道握手直连物理网关
        $endpointRoute = Install-VpsHotspotEndpointRoute -EndpointIp $endpointIp
        $state = [PSCustomObject]@{
            Version = 2
            StartedAt = [DateTimeOffset]::Now.ToString('o')
            CorePid = 0
            EndpointRoute = $endpointRoute
            Forwarding = @()
            Ipv6Bindings = @()
            FirewallInstalled = $false
        }
        Write-VpsHotspotJsonFile -Path $script:StatePath -Value $state

        # 2) 生成运行时配置并启动核心
        Write-VpsHotspotRuntimeYaml -Config $cfg
        $core = Start-VpsHotspotCore -MixedPort $cfg.MixedPort
        $state.CorePid = [int]$core.Id
        Write-VpsHotspotJsonFile -Path $script:StatePath -Value $state
        $null = Wait-VpsHotspotTunAdapter -TunAlias $cfg.TunAlias

        # 3) 出口预检：必须等于期望出口，否则终止（fail-close）
        $observedEgress = Get-VpsHotspotObservedEgress -ProxyPort $cfg.MixedPort -ProbeUrl $cfg.ProbeUrl
        if (-not (Test-VpsHotspotEgress -Actual $observedEgress -Expected $cfg.ExpectedIpv4)) {
            throw "出口预检失败。期望 $($cfg.ExpectedIpv4)，实际 [$observedEgress]。热点未开启。"
        }

        # 4) fail-close 防火墙：热点网段禁止从物理网卡出站
        Install-VpsHotspotFailCloseFirewall -HotspotCidr $cfg.HotspotCidr
        $state.FirewallInstalled = $true
        Write-VpsHotspotJsonFile -Path $script:StatePath -Value $state

        # 5) 写入热点名称/密码并开启移动热点（上游 = TUN）
        $manager = Get-VpsHotspotManager
        Set-VpsHotspotAccessPointConfig -Manager $manager -Ssid $cfg.HotspotSsid -Password $cfg.HotspotPassword
        Start-VpsHotspotAccessPoint -TunAlias $cfg.TunAlias
        Start-Sleep -Seconds 2
        if (-not (Get-VpsHotspotActive -Strict)) {
            throw 'Windows 移动热点未能保持开启。'
        }

        # 6) 定位热点网卡，禁用会话自动产生的 ICS
        $hotspotAdapter = Get-VpsHotspotAdapter -GatewayIp $cfg.HotspotGateway
        Disable-VpsHotspotSessionIcs -HotspotAdapterName ([string]$hotspotAdapter.Name)

        # 7) 开启 TUN 与热点网卡的 IPv4 转发
        $tunAdapter = Get-NetAdapter -Name $cfg.TunAlias -ErrorAction Stop
        $forwarding = Get-VpsHotspotForwardingSnapshot -TunAdapter $tunAdapter -HotspotAdapter $hotspotAdapter
        $state.Forwarding = @($forwarding)
        Write-VpsHotspotJsonFile -Path $script:StatePath -Value $state
        Enable-VpsHotspotForwarding -ForwardingState $forwarding

        # 8) IPv6 加固：禁用热点网卡的 IPv6
        if ($cfg.Ipv6Hardening) {
            $binding = Get-VpsHotspotIpv6Binding -Adapter $hotspotAdapter
            if ($null -ne $binding) {
                $state.Ipv6Bindings = @($binding)
                if ($binding.OriginalEnabled) {
                    Set-VpsHotspotIpv6Binding -Adapter $hotspotAdapter -Enabled $false
                }
                Write-VpsHotspotJsonFile -Path $script:StatePath -Value $state
            }
        }

        # 9) 终检
        $activeSharing = @(Get-VpsHotspotIcsState | Where-Object { $_.SharingEnabled })
        if ($activeSharing.Count -ne 0) {
            $sharingSummary = ($activeSharing | ForEach-Object { "$($_.Name):$($_.SharingType)" }) -join ', '
            throw "会话 ICS 清理失败，仍存在共享：$sharingSummary"
        }
        if (-not (Get-VpsHotspotActive -Strict)) {
            throw '移动热点在会话清理后停止，无法继续。'
        }
        $directEgress = Get-VpsHotspotDirectEgress

        $result = [PSCustomObject]@{
            Status = 'Running'
            StartedAt = $state.StartedAt
            CorePid = [int]$state.CorePid
            CoreRunning = $true
            HotspotActive = $true
            HotspotAdapter = [string]$hotspotAdapter.Name
            HotspotGateway = $cfg.HotspotGateway
            HotspotSsid = $cfg.HotspotSsid
            TunAdapter = [string]$tunAdapter.Name
            ExpectedEgress = $cfg.ExpectedIpv4
            ObservedProxyEgress = $observedEgress
            DirectPCEgress = $directEgress
            IcsEnabledCount = $activeSharing.Count
            FirewallGroup = $script:FirewallGroup
            FinishedAt = [DateTimeOffset]::Now.ToString('o')
        }
        Write-VpsHotspotJsonFile -Path $script:ResultPath -Value $result

        Write-Host 'VPS 热点会话已开启。' -ForegroundColor Green
        Write-Host "  手机出口（实测）：$observedEgress"
        Write-Host "  电脑直连出口：$directEgress"
        Write-Host "  热点名称：$($cfg.HotspotSsid)（会话期间电脑流量同样走 VPS，属预期行为）"
        return $result
    }
    catch {
        if ($null -ne $state) {
            try { Invoke-VpsHotspotSessionStop -Reason 'Start failed; fail-close cleanup' -ErrorAction SilentlyContinue | Out-Null } catch { }
        }
        throw
    }
}

# ---------------------------------------------------------------------------
# 动作：会话关闭
# ---------------------------------------------------------------------------
function Invoke-VpsHotspotSessionStop {
    param([string]$Reason = 'Manual stop')

    $state = Read-VpsHotspotJsonFile -Path $script:StatePath
    $errors = @()

    if ($null -ne $state) {
        if ($null -ne $state.Forwarding) {
            try { Restore-VpsHotspotForwarding -ForwardingState $state.Forwarding } catch { $errors += $_.Exception.Message }
        }
        if ($null -ne $state.Ipv6Bindings) {
            try { Restore-VpsHotspotIpv6Bindings -Ipv6Bindings $state.Ipv6Bindings } catch { $errors += $_.Exception.Message }
        }
    }

    try { Stop-VpsHotspotAccessPoint } catch { $errors += $_.Exception.Message }
    try { $null = Stop-VpsHotspotCoreProcesses } catch { $errors += $_.Exception.Message }

    if ($null -ne $state -and $null -ne $state.EndpointRoute) {
        try { Remove-VpsHotspotEndpointRoute -RouteState $state.EndpointRoute } catch { $errors += $_.Exception.Message }
    }
    try { Remove-VpsHotspotFailCloseFirewall } catch { $errors += $_.Exception.Message }

    if ($errors.Count -gt 0) {
        $result = [PSCustomObject]@{
            Status = 'CleanupFailed'
            Reason = $Reason
            Errors = @($errors)
            FinishedAt = [DateTimeOffset]::Now.ToString('o')
        }
        Write-VpsHotspotJsonFile -Path $script:ResultPath -Value $result
        throw ($errors -join [Environment]::NewLine)
    }

    Remove-Item -LiteralPath $script:StatePath -Force -ErrorAction SilentlyContinue
    $result = [PSCustomObject]@{
        Status = 'Stopped'
        Reason = $Reason
        HotspotActive = Get-VpsHotspotActive
        CoreRunning = $false
        DirectEgress = Get-VpsHotspotDirectEgress
        FinishedAt = [DateTimeOffset]::Now.ToString('o')
    }
    Write-VpsHotspotJsonFile -Path $script:ResultPath -Value $result
    return $result
}

# 状态文件丢失时的兜底清理（不依赖会话快照）
function Invoke-VpsHotspotSweep {
    $errors = @()
    try { Stop-VpsHotspotAccessPoint } catch { $errors += $_.Exception.Message }
    try { $null = Stop-VpsHotspotCoreProcesses } catch { $errors += $_.Exception.Message }
    try { Remove-VpsHotspotFailCloseFirewall } catch { $errors += $_.Exception.Message }
    try {
        $config = Read-VpsHotspotConfig
        if ($null -ne $config) {
            $cfg = Resolve-VpsHotspotConfig -Config $config
            $endpointIp = Resolve-VpsHotspotEndpoint -Server $cfg.Server
            Get-NetRoute -AddressFamily IPv4 -DestinationPrefix "$endpointIp/32" -PolicyStore ActiveStore -ErrorAction SilentlyContinue |
                Where-Object { [int]$_.RouteMetric -eq 0 } |
                Remove-NetRoute -Confirm:$false -ErrorAction Stop
        }
    }
    catch { $errors += $_.Exception.Message }
    return @($errors)
}

# ---------------------------------------------------------------------------
# 动作：卸载
# ---------------------------------------------------------------------------
function Invoke-VpsHotspotUninstall {
    param([switch]$RemoveConfig, [switch]$RemoveCore)

    Assert-VpsHotspotAdministrator

    $state = Read-VpsHotspotJsonFile -Path $script:StatePath
    if ($null -ne $state) {
        Invoke-VpsHotspotSessionStop -Reason 'Uninstall' | Out-Null
    }
    else {
        $sweepErrors = Invoke-VpsHotspotSweep
        if ($sweepErrors.Count -gt 0) {
            Write-Host '兜底清理警告：' -ForegroundColor Yellow
            $sweepErrors | ForEach-Object { Write-Host "  - $_" }
        }
    }

    if (Test-Path -LiteralPath $script:RuntimeDir) {
        Remove-Item -LiteralPath $script:RuntimeDir -Recurse -Force -ErrorAction SilentlyContinue
    }
    if ($RemoveCore -and (Test-Path -LiteralPath $script:CoreDir)) {
        Remove-Item -LiteralPath $script:CoreDir -Recurse -Force -ErrorAction SilentlyContinue
    }
    if ($RemoveConfig -and (Test-Path -LiteralPath $script:ConfigPath)) {
        Remove-Item -LiteralPath $script:ConfigPath -Force -ErrorAction SilentlyContinue
    }
    Remove-Item -LiteralPath $script:StatePath, $script:ResultPath, $script:CheckPath, $script:DeployPath -Force -ErrorAction SilentlyContinue

    Write-Host '卸载完成。'
    if ($RemoveConfig) { Write-Host '  配置文件（含私钥）已删除。' }
    if ($RemoveCore) { Write-Host '  核心程序已删除。' }
    if (-not $RemoveCore) { Write-Host "  核心程序保留在：$script:CoreDir" }
    if (-not $RemoveConfig) { Write-Host "  配置文件保留在：$script:ConfigPath" }
}

# ---------------------------------------------------------------------------
# 动作：部署前检查（不需要管理员权限）
# ---------------------------------------------------------------------------
function Invoke-VpsHotspotCheck {
    $items = @()

    $isAdmin = $false
    try { Assert-VpsHotspotAdministrator; $isAdmin = $true } catch { }
    $items += [PSCustomObject]@{ Step = 'Admin'; Ok = $isAdmin; Message = if ($isAdmin) { '已具备管理员权限' } else { '未以管理员权限运行' } }

    $cfg = $null
    $config = Read-VpsHotspotConfig
    if ($null -eq $config) {
        $items += [PSCustomObject]@{ Step = 'Config'; Ok = $false; Message = 'config.json 不存在，请先在设置窗口填写并保存' }
    }
    else {
        try {
            $cfg = Resolve-VpsHotspotConfig -Config $config
            Assert-VpsHotspotConfigValid -Config $cfg | Out-Null
            $items += [PSCustomObject]@{ Step = 'Config'; Ok = $true; Message = '配置完整且格式正确' }
        }
        catch {
            $items += [PSCustomObject]@{ Step = 'Config'; Ok = $false; Message = $_.Exception.Message }
            $cfg = $null
        }
    }

    $coreExists = Test-Path -LiteralPath $script:CorePath
    $coreMessage = if ($coreExists) { '核心程序已就绪' } else { '核心程序缺失，请执行一键部署' }
    $items += [PSCustomObject]@{ Step = 'Core'; Ok = $coreExists; Message = $coreMessage }

    $wifi = @(Get-NetAdapter -IncludeHidden -ErrorAction SilentlyContinue |
        Where-Object { $_.InterfaceDescription -match 'Wi-?Fi|Wireless|802\.11' })
    $items += [PSCustomObject]@{ Step = 'WiFiAdapter'; Ok = ($wifi.Count -gt 0); Message = if ($wifi.Count -gt 0) { "检测到 $($wifi.Count) 个 Wi-Fi 相关网卡" } else { '未检测到 Wi-Fi 网卡，无法开启热点' } }

    if ($null -ne $cfg) {
        foreach ($port in @($cfg.MixedPort, $cfg.DnsPort)) {
            $listeners = @(Get-NetTCPConnection -State Listen -LocalPort $port -ErrorAction SilentlyContinue)
            $items += [PSCustomObject]@{ Step = "Port$port"; Ok = ($listeners.Count -eq 0); Message = if ($listeners.Count -eq 0) { "端口 $port 空闲" } else { "端口 $port 已被占用" } }
        }
    }

    $statePresent = Test-Path -LiteralPath $script:StatePath
    $items += [PSCustomObject]@{ Step = 'Session'; Ok = (-not $statePresent); Message = if ($statePresent) { '存在未关闭的会话' } else { '无进行中的会话' } }

    $result = [PSCustomObject]@{
        Status = if (@($items | Where-Object { -not $_.Ok }).Count -eq 0) { 'Ready' } else { 'NotReady' }
        Items = @($items)
        CheckedAt = [DateTimeOffset]::Now.ToString('o')
    }
    Write-VpsHotspotJsonFile -Path $script:CheckPath -Value $result
    $result | Format-List
    return $result
}

# ---------------------------------------------------------------------------
# 动作：状态查询
# ---------------------------------------------------------------------------
function Invoke-VpsHotspotStatus {
    $state = Read-VpsHotspotJsonFile -Path $script:StatePath
    $config = Read-VpsHotspotConfig
    $cfg = $null
    if ($null -ne $config) {
        try {
            $cfg = Resolve-VpsHotspotConfig -Config $config
            Assert-VpsHotspotConfigValid -Config $cfg | Out-Null
        }
        catch { }
    }

    $coreRunning = Test-VpsHotspotCoreProcess -State $state
    $observed = $null
    if ($coreRunning -and $null -ne $cfg) {
        $observed = Get-VpsHotspotObservedEgress -ProxyPort $cfg.MixedPort -ProbeUrl $cfg.ProbeUrl
    }

    $result = [PSCustomObject]@{
        Status = if ($null -eq $state) { 'Stopped' } else { 'StatePresent' }
        StatePresent = ($null -ne $state)
        CoreRunning = $coreRunning
        HotspotActive = Get-VpsHotspotActive
        ConfigValid = ($null -ne $cfg)
        CoreExists = Test-Path -LiteralPath $script:CorePath
        ExpectedEgress = if ($null -ne $cfg) { $cfg.ExpectedIpv4 } else { $null }
        ObservedProxyEgress = $observed
        DirectPCEgress = Get-VpsHotspotDirectEgress
        CheckedAt = [DateTimeOffset]::Now.ToString('o')
    }
    Write-VpsHotspotJsonFile -Path $script:ResultPath -Value $result
    $result | Format-List
    return $result
}

# ---------------------------------------------------------------------------
# 入口
# ---------------------------------------------------------------------------
if ($Library) {
    return
}

try {
    if ($Start) {
        Invoke-VpsHotspotSessionStart | Out-Null
        return
    }
    if ($Stop) {
        Assert-VpsHotspotAdministrator
        Invoke-VpsHotspotSessionStop | Out-Null
        return
    }
    if ($Status) {
        Invoke-VpsHotspotStatus | Out-Null
        return
    }
    if ($Check) {
        Invoke-VpsHotspotCheck | Out-Null
        return
    }
    if ($Deploy) {
        Invoke-VpsHotspotDeploy | Out-Null
        return
    }
    if ($Uninstall) {
        Invoke-VpsHotspotUninstall -RemoveConfig:$RemoveConfig -RemoveCore:$RemoveCore
        return
    }
    Write-Host '未指定动作。可用参数：-Deploy / -Start / -Stop / -Status / -Check / -Uninstall'
}
catch {
    New-Item -ItemType Directory -Force -Path $script:LogDir | Out-Null
    $details = @(
        "Time: $([DateTimeOffset]::Now.ToString('o'))"
        "Message: $($_.Exception.Message)"
        "Type: $($_.Exception.GetType().FullName)"
        "Stack: $($_.ScriptStackTrace)"
    ) -join [Environment]::NewLine
    [IO.File]::WriteAllText($script:ErrorLogPath, $details + [Environment]::NewLine, [Text.UTF8Encoding]::new($false))
    Write-Host $details -ForegroundColor Red
    exit 1
}
