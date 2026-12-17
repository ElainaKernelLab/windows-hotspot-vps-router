# VPS 热点开关 V3（VPS-Hotspot-V3）

把 Windows 电脑变成“随身 VPS 路由器”：手机连上电脑的 Wi-Fi 热点，出口 IP 即为你 VPS 的公网 IP。

- 无需在手机上装任何 VPN 软件
- 一键部署：自动下载 mihomo 核心（支持断点续传与镜像列表）
- fail-close：隧道断开 = 手机断网，绝不回退本地宽带
- 绿色软件：解压即用，卸载按钮完整清理系统改动
- **V3 现代 UI**：白色 + 初音色 `#39C5BB` 的卡片式界面（左侧导航/状态栏、主区操作卡、底栏作者链接）

> V3 是 V2 的**纯界面迭代**：引擎、配置格式、会话行为与 V2 完全一致，并**共用会话标识**
> （TUN 网卡名 `VPS-Hotspot-V2-TUN`、防火墙组 `VPS-Hotspot-V2-FailClose`、端口 17898/15354），
> 因此可以直接接管/清理 V2 残留。**请勿同时运行 V2 与 V3。**

<p align="center">
  <a href="docs/preview-main.png"><img src="docs/preview-main.png" width="880"
     alt="VPS 热点开关 V3 主界面：左侧为导航与会话状态卡，右侧为一键部署、热点会话、设置、排障检查四张操作卡与运行日志"></a>
</p>
<p align="center"><sub>V3 主界面 · 开发期预览截图，图中 IP 均为示例数据 · 点击查看大图</sub></p>

## 下载

发行包：[`release/VPS-Hotspot-V3-v3.0.0.zip`](release/VPS-Hotspot-V3-v3.0.0.zip)（解压即用）。
包内不含 mihomo 核心，首次「一键部署」时自动下载（约 61 MB，支持断点续传）。

> 若点开下载无反应：部分网络环境无法访问 `raw.githubusercontent.com`。
> 改用仓库首页 **Code → Download ZIP**（走 `codeload.github.com`，通常可用），
> 解压后在 `release\` 目录里取发行包。

## 快速开始

1. 解压发行包，双击 `VPS-Hotspot-V3.exe`（需管理员权限）；
2. 「设置」填写参数（VPS 服务器、WireGuard 密钥等），密钥可在「密钥工具」页一键生成；
3. 「一键部署」卡点「部署」，自动下载核心并写入热点名称/密码；
4. 「热点会话」卡点「开启」，手机连 Wi-Fi 后访问 https://api.ipify.org 验证出口 IP。

> 注意：会话模式 = 开启期间电脑本机的全部流量也走 VPS。

## 界面（V3）

- **左侧栏**：应用标识与版本 pill、会话状态行；导航（控制面板 / 设置 / 密钥工具）；
  会话状态卡（热点 / 核心 / 隧道 / 出口 IP）与运行环境卡（管理员权限、系统、DPI）。
- **主区**：标题 + 自动刷新开关；四张操作卡（一键部署 / 热点会话 / 设置 / 排障检查），
  维护区（卸载，含保留配置选项）与实时日志卡。
- **底栏**：作者 GitHub [ElainaKernelLab](https://github.com/ElainaKernelLab)、
  打开程序目录、打开日志目录、版本文字。
- **设置窗体**：基础 / 高级 / 密钥工具 三页；私钥默认掩码、可勾选显示，只写本机 `config.json`。

界面截图（开发期预览 harness 截取，见 `docs/preview-*.png`）：主界面见页首大图，设置窗体三页如下。

<table>
  <tr>
    <td align="center"><a href="docs/preview-settings.png"><img src="docs/preview-settings.png" width="250" alt="设置窗体 · 基础页"></a><br><sub>设置 · 基础</sub></td>
    <td align="center"><a href="docs/preview-adv.png"><img src="docs/preview-adv.png" width="250" alt="设置窗体 · 高级页"></a><br><sub>设置 · 高级</sub></td>
    <td align="center"><a href="docs/preview-keys.png"><img src="docs/preview-keys.png" width="250" alt="设置窗体 · 密钥工具页"></a><br><sub>设置 · 密钥工具</sub></td>
  </tr>
</table>

高 DPI 说明：进程为 **System DPI Aware**，按系统 DPI 统一缩放布局与渲染；
在多屏不同缩放的环境下，非主屏由 DWM 做位图缩放（物理尺寸跟随主屏缩放比例），
换取“布局基准 == 渲染基准”，杜绝文字裁切。

## 文档

**[文档总览](docs/wiki/README.md)** —— 阅读顺序、快速上手与验证状态。

- [01 · 概览与架构](docs/wiki/01-概览与架构.md)
- [02 · VPS 部署指南](docs/wiki/02-VPS部署指南.md)
- [03 · Windows 使用指南](docs/wiki/03-Windows使用指南.md)
- [04 · 常见问题排障](docs/wiki/04-常见问题排障.md)
- [05 · 卸载与安全说明](docs/wiki/05-卸载与安全说明.md)
- [V3 UI 现代化计划与验证记录](docs/plan/2026-12-17-v3-ui-modernization.md)

## 目录结构

```
src/gui/      图形界面（C# / WinForms / .NET Framework 4.8，csc 直接编译）
src/gui/preview/  开发期预览 harness 与截图脚本（免 UAC，仅开发用）
src/engine/   执行引擎（PowerShell 5.1，含 67 项单元测试）
scripts/      构建与发行脚本
dist/         组装好的程序目录（由 build.cmd 生成，不入库）
release/      发行 zip（可直接下载解压使用）
docs/         wiki、界面截图与开发计划
```

## 从源码构建

```
cd src\gui
build.cmd        # 生成 ..\..\dist\VPS-Hotspot-V3.exe 并组装 dist
```

打包发行 zip：

```
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\make-release.ps1
```

运行引擎测试（无需管理员）：

```
powershell -NoProfile -ExecutionPolicy Bypass -File src\engine\test-vps-hotspot-engine.ps1
```

免 UAC 预览界面（开发用，不触发任何系统改动）：

```
cd src\gui
build-preview.cmd
preview\bin\VPS-Hotspot-V3-Preview.exe main      # 或 settings / adv / keys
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

# VPS-Hotspot-V3

Turns a Windows PC into a portable "VPS router": phones connect to the PC's Wi-Fi hotspot and
egress through your VPS's public IP — no VPN app needed on the phone.

- One-click deploy: downloads the mihomo core automatically (resumable downloads, mirror list)
- Fail-close: if the tunnel dies, the hotspot goes offline — never falls back to home broadband
- Portable: unzip and run; uninstall button fully cleans up system changes
- V3 refresh: modern white + `#39C5BB` card-based UI (sidebar navigation, action cards, footer links)

V3 is a UI-only iteration of V2: same engine, same config format, same session identifiers
(TUN adapter name, firewall group, ports), so it can take over and clean up V2 leftovers.
Do not run V2 and V3 at the same time.

UI screenshots: [main window](docs/preview-main.png) · [settings](docs/preview-settings.png) ·
[advanced](docs/preview-adv.png) · [key tools](docs/preview-keys.png).

Quick start: unzip → run `VPS-Hotspot-V3.exe` as administrator → fill in settings (server,
WireGuard keys — generate them in the built-in "Key tools" tab) → click Deploy → Start.
Then verify the phone's egress at https://api.ipify.org.

Note: in session mode, all traffic of the host PC also goes through the VPS while active.

Author: [ElainaKernelLab](https://github.com/ElainaKernelLab)

<p align="center">
  <img src="docs/meme.jpg" width="300" alt="六格动漫表情图，每格配一句中文吐槽字幕">
</p>