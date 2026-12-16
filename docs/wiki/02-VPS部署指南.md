# 02 · VPS 部署指南

本页只讲 **VPS 那一端**。Windows 本机端见 [03 · Windows 使用指南](03-Windows使用指南.md)。

## 准备

- 一台有公网 IPv4 的 VPS（Debian 12 / Ubuntu 22.04 均可，下文以 Debian 为例）；
- 能 SSH 登录的 root 或 sudo 用户；
- 允许 UDP 入站端口（下面用默认的 `51820`）。

> 想要“固定住宅出口”？那取决于 VPS 本身在哪个机房。程序只负责把你送进 VPS，VPS 出口是什么 IP 就是什么 IP。

## 1. 安装 WireGuard

```bash
apt update
apt install -y wireguard wireguard-tools
```

内核模块检查（没输出错误即可）：

```bash
modprobe wireguard
```

## 2. 生成服务端密钥

```bash
cd /etc/wireguard
umask 077
wg genkey | tee server_private.key | wg pubkey > server_public.key
cat server_public.key
```

把输出的**服务器公钥**记下来，稍后填进 Windows 程序的「设置 → 服务器公钥」。

> 私钥 `server_private.key` 留在服务器上，不要发给任何人，也不要贴进本程序。

## 3. 编写 wg0.conf

```bash
nano /etc/wireguard/wg0.conf
```

内容（把 `<...>` 换成你的实际值）：

```ini
[Interface]
# 服务器私钥：cat /etc/wireguard/server_private.key 的输出
PrivateKey = <服务器私钥>
# 隧道内网段，客户端用 10.66.66.2/32
Address = 10.66.66.1/24
ListenPort = 51820

# 转发与 NAT（保存后执行，见第 4 步）
PostUp = sysctl -w net.ipv4.ip_forward=1
PostUp = iptables -t nat -A POSTROUTING -s 10.66.66.0/24 -o eth0 -j MASQUERADE
PostDown = iptables -t nat -D POSTROUTING -s 10.66.66.0/24 -o eth0 -j MASQUERADE

[Peer]
# 客户端公钥：Windows 程序「密钥工具」页生成/显示
PublicKey = <客户端公钥>
AllowedIPs = 10.66.66.2/32
```

要点：

- `-o eth0` 换成你 VPS 实际的公网网卡名（`ip route | grep default` 可以看到，一般是 `eth0` 或 `ens3`）；
- `AllowedIPs = 10.66.66.2/32` 只放行客户端这一个地址；
- 服务器上不需要写 `0.0.0.0/0`——客户端那边才用全流量路由。

## 4. 启动并验证

```bash
chmod 600 /etc/wireguard/wg0.conf
systemctl enable --now wg-quick@wg0
wg show
```

`wg show` 应显示 interface 存在、`listening port: 51820`。

## 5. 放行防火墙端口

ufw（如果装了）：

```bash
ufw allow 51820/udp
```

云厂商安全组：放行 UDP `51820`（或你自定义的端口）入站。

## 6. 验收方法（等 Windows 端配置好后）

Windows 端「开启热点」成功后，手机连上热点访问：

- https://api.ipify.org —— 应显示 VPS 的公网 IP；
- https://api.ip.sb/ip —— 第二确认；
- https://ifconfig.me/ip —— 第三确认。

三个站都显示 VPS IP，链路才算通。若手机直接断网，见 [04 · 常见问题排障](04-常见问题排障.md)。

## 可选：VPS 端开启 BBR（改善跨境速度）

```bash
cat >> /etc/sysctl.conf <<'EOF'
net.core.default_qdisc = fq
net.ipv4.tcp_congestion_control = bbr
EOF
sysctl -p
```

对 UDP 隧道本身影响有限，但隧道里的 TCP 流量（网页、视频）会受益。
