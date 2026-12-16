# VPS 热点开关 V2（VPS-Hotspot-V2）

把 Windows 电脑变成“随身 VPS 路由器”：手机连上电脑的 Wi-Fi 热点，出口 IP 即为你 VPS 的公网 IP。

- 无需在手机上装任何 VPN 软件
- 一键部署：自动下载 mihomo 核心（支持断点续传与镜像列表）
- fail-close：隧道断开 = 手机断网，绝不回退本地宽带
- 绿色软件：解压即用，卸载按钮完整清理系统改动

## 下载

发行包：[`release/VPS-Hotspot-V2-v1.0.0.zip`](release/VPS-Hotspot-V2-v1.0.0.zip)（约 200 KB，解压即用）。
包内不含 mihomo 核心，首次「一键部署」时自动下载（约 61 MB，支持断点续传）。

> 若点开下载无反应：部分网络环境无法访问 `raw.githubusercontent.com`。
> 改用仓库首页 **Code → Download ZIP**（走 `codeload.github.com`，通常可用），
> 解压后在 `release\` 目录里取发行包。

## 快速开始

1. 解压发行包，双击 `VPS-Hotspot-V2.exe`（需管理员权限）；
2. 「设置」填写参数（VPS 服务器、WireGuard 密钥等），密钥可在「密钥工具」页一键生成；
3. 「一键部署」自动下载核心并写入热点名称/密码；
4. 「开启热点」，手机连 Wi-Fi 后访问 https://api.ipify.org 验证出口 IP。

> 注意：会话模式 = 开启期间电脑本机的全部流量也走 VPS。

## 文档

**[文档总览](docs/wiki/README.md)** —— 阅读顺序、快速上手与验证状态。

- [01 · 概览与架构](docs/wiki/01-概览与架构.md)
- [02 · VPS 部署指南](docs/wiki/02-VPS部署指南.md)
- [03 · Windows 使用指南](docs/wiki/03-Windows使用指南.md)
- [04 · 常见问题排障](docs/wiki/04-常见问题排障.md)
- [05 · 卸载与安全说明](docs/wiki/05-卸载与安全说明.md)
- [开发计划与任务分解](docs/plan/2026-12-17-v2-development-plan.md)

## 目录结构

```
src/gui/      图形界面（C# / WinForms / .NET Framework 4.8，csc 直接编译）
src/engine/   执行引擎（PowerShell 5.1，含 67 项单元测试）
scripts/      构建与发行脚本
dist/         组装好的程序目录（由 build.cmd 生成，不入库）
release/      发行 zip（可直接下载解压使用）
docs/         wiki 与开发计划
```

## 从源码构建

```
cd src\gui
build.cmd        # 生成 ..\..\dist\VPS-Hotspot-V2.exe 并组装 dist
```

打包发行 zip：

```
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\make-release.ps1
```

运行引擎测试（无需管理员）：

```
powershell -NoProfile -ExecutionPolicy Bypass -File src\engine\test-vps-hotspot-engine.ps1
```

## 工作原理

手机 → Windows 移动热点（NAT）→ mihomo TUN → WireGuard → VPS → 互联网。
热点网段被防火墙禁止直连物理网卡；核心/隧道任一失效即 fail-close 断网，不回退宽带。

## 安全

私钥只保存在本机 `config.json` 与运行期 `runtime\mihomo.yaml`，不写日志、不进状态 JSON。
`config.json`、`core/`、`runtime/`、`state/`、`logs/` 均已被 .gitignore 排除，请勿手动提交。

## License

[MIT](LICENSE)

---

# VPS-Hotspot-V2

Turns a Windows PC into a portable "VPS router": phones connect to the PC's Wi-Fi hotspot and
egress through your VPS's public IP — no VPN app needed on the phone.

- One-click deploy: downloads the mihomo core automatically (resumable downloads, mirror list)
- Fail-close: if the tunnel dies, the hotspot goes offline — never falls back to home broadband
- Portable: unzip and run; uninstall button fully cleans up system changes

Quick start: unzip → run `VPS-Hotspot-V2.exe` as administrator → fill in settings (server,
WireGuard keys — generate them in the built-in "Key tools" tab) → click Deploy → Start.
Then verify the phone's egress at https://api.ipify.org.

Note: in session mode, all traffic of the host PC also goes through the VPS while active.
