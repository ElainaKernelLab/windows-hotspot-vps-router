# V3 UI 现代化 · 实施计划与验证记录

> 日期：2026-12-17 · 状态：实施完成，待用户真机验收
> 范围：仅 UI 现代化迭代。引擎、配置格式、会话行为与 V2 逐字节一致。

**Goal:** 在 V2 功能完全不变的前提下，把界面替换为参考图（Safe Code 风格）的现代卡片式 UI：白色 + 初音色 `#39C5BB`，底栏加入作者 GitHub 链接。

**Architecture:** WinForms（.NET Framework 4.8，csc 直接编译）自绘控件族（CardPanel / ActionCard / InfoCard / NavItem / FlatButton 等）+ DpiForm 基类统一 DPI 缩放；引擎仍为独立 PowerShell 5.1 脚本，GUI 经 `cmd /c powershell -File … > tmp 2>&1` 桥接（防死锁、600s 超时 taskkill /T /F）。

**Tech Stack:** C# 5 语法限制 / WinForms / GDI+ 自绘 / Segoe MDL2 Assets 字形图标 / PowerShell 5.1 引擎 / csc.exe v4.0.30319。

**Spec:** 用户原话——「版本迭代至V3，新开一个文件夹，在V2的功能保持不变的前提，把UI风格替换如图所示的"现代风格"，就以白色和"初音色#39c5bb"作为主题色吧……底下就加入我的个人github的链接，就像图片所示那样子」+ Safe Code 截图。

## Global Constraints

- 引擎与测试逐字节复制 V2（`src/engine/vps-hotspot-engine.ps1`、`test-vps-hotspot-engine.ps1`），功能不变的最硬保证。
- V1/V2 目录不动；不执行 git init/commit/push（用户自行上传）。
- 仓库不得含真实密钥/订阅/作者 VPS 信息；文档只用占位符或 RFC5737 文档 IP。
- PowerShell 5.1 兼容 + 严格模式；PS 源码 UTF-8 带 BOM；C# 限 C# 5 语法；batch 为 CRLF + ASCII 注释。
- 私钥/密码只由用户本机输入或生成，不进聊天、日志、交付文件。

---

## 决策 1：V3 与 V2 共用会话标识（而非新开标识）

| 标识 | 值（沿用 V2） |
|---|---|
| TUN 网卡名 | `VPS-Hotspot-V2-TUN` |
| 防火墙组 | `VPS-Hotspot-V2-FailClose` |
| 核心混合端口 / DNS 端口 | 17898 / 15354 |

理由：V3 是 V2 的 **UI 迭代**，不是并行产品。共用标识使 V3 能直接接管运行中的 V2 会话、
并在「卸载…」时清理 V2 残留（防火墙规则、TUN 网卡、ICS、路由）。若新开标识，V2 残留将无人清理。
代价与约束：**V2 与 V3 不得同时运行**（会争抢同一 TUN/端口/防火墙组）；已写入 README、wiki 01/03 与程序内 README.txt。
`config.example.json` 默认值不变，故 V2 的 `config.json` 可直接被 V3 读取。

## 决策 2：界面映射（参考图 → V3）

| 参考图元素 | V3 对应 |
|---|---|
| 左栏账户标识 | 应用图标 + 「VPS 热点开关」+ V3 pill + 会话状态行 |
| 左栏导航 pills | NavItem：控制面板 / 设置 / 密钥工具 |
| 左栏服务器信息卡 | 会话状态卡：热点 / 核心 / 隧道 / 手机出口（实测）/ 电脑直连出口 |
| 左栏网络环境卡 | 运行环境卡：管理员权限 / 系统版本 / DPI / 引擎路径 |
| 主区图标+标题+描述+按钮卡片 | 四张 ActionCard：一键部署 / 热点会话 / 设置 / 排障检查 |
| （新增维护区） | 卸载卡（Compact，「卸载…」Danger 按钮，含保留配置选项） |
| （新增日志区） | 实时日志卡（引擎输出尾随） |
| 底栏推荐/群/链接 | 底栏：GitHub · ElainaKernelLab（https://github.com/ElainaKernelLab）· 打开程序目录 · 打开日志目录 · 版本文字 |

主题色板：Accent `#39C5BB`、AccentDeep `#0F766E`、AccentSoft `#E6F7F5`、Ink `#1F2937`、
InkSoft `#6B7280`、InkFaint `#9CA3AF`、Line `#E3E8E8`、PageBg `#F7F9F9`、
Ok `#16A34A`、Warn `#B45309`、Bad `#B42318`、BadSoft `#FDF0EF`、LogBg `#FBFCFC`、卡片白 `#FFFFFF`。

## 决策 3：高 DPI —— System DPI Aware（三层根因取证后的最终决策）

验证环境：主屏高 DPI（175%，168 DPI）+ 副屏 100%（96 DPI）的多屏组合。

取证链（预览 harness diag 模式，PRE/POST/POST2 三时点 + 多屏对照）：

1. **层 1**：.NET Framework 4.8 `Control.DeviceDpi` 缓存失真——PMv2 进程落在 96 DPI 副屏时仍返回 96/旧值，不可信 → 弃用。
2. **层 2**：子控件句柄晚于 OnLoad 布局创建，任何"取当前控件 DPI"的 fallback 都可能与窗口 DPI 不一致 → 布局基准分裂。
3. **层 3（铁证）**：副屏 diag 输出 `GetDpiForWindow=96 … GraphicsDpi=168 FontHeight=27`——
   **PMv2 + WinForms 4.8 下 GDI/GDI+ 字体渲染跟随线程/系统 DPI，不跟随 GetDpiForWindow 的按屏值**。
   布局按 96 算、渲染按 168 画 → 文字半裁。此为框架层行为，应用层无法在 PMv2 下对齐两个基准。

决策：进程改 **System DPI Aware**（`app.manifest` 与 `preview.manifest` 的 `dpiAwareness=System`，
`app.config` 同步 `DpiAwareness=System`）；`DpiUtil.Of()` 统一取 `GetDpiForSystem()`（fallback 屏幕 DC LOGPIXELSX）。
System-aware 下 DWM 对非主屏做位图缩放，**布局基准 == 渲染基准恒成立**。
代价：副屏（100%）上窗口物理尺寸按主屏 175% 缩放呈现（偏大），属可接受 trade-off；主屏效果不变。
DpiForm 基类：逻辑尺寸（96 基准）× 系统 DPI；OnLoad/OnShown/OnResize/OnDpiChanged 统一
ApplyLogicalSizes + Relayout；dpiBusy 守卫防 OnResize 回授、started 守卫防 ctor 期重排。

修复后 diag（副屏放置）：`ProcessAwareness=1 ThreadCtxIsPMv2=False … Client=1890x1435 …
ChildDpi=168 DpiUtilOfForm=168 GraphicsDpi=168`，POST2 稳定；主/副屏截图均无裁切。

## 决策 4：TabControl 主题灰的清除（Region 方案）

设置窗体三页用 TabControl + OwnerDrawFixed 自绘标签。主题仍会把**标签条剩余空白**与
**页区内边距**画成系统灰（`BackColor` 无效）。尝试与教训：

1. `settingsTabs.BackColor=White`：无效（主题绘制不走 BackColor）。
2. 白色盖板 Panel 加进 `TabControl.Controls`：**运行时崩溃**——`TabControl.ControlCollection.Add`
   只接受 TabPage（反射构造取到 ArgumentException 栈）。改挂窗体可行但需跟随坐标。
3. `TabAppearance.Buttons`：去掉页区外框线，但给每个标签加按钮式边框（观感倒退），且 4px 灰内边距仍在。
4. **最终**：Normal 外观 + 窗口 `Region = union(标签矩形条, DisplayRectangle)`，把灰区整体排除、
   露出窗体白底；Region 随 DPI/resize 在 ScaleFixedLayout 重算。
   配套：`preview/capture.ps1` 先 `g.Clear(White)` 再 PrintWindow——Region 排除区 PrintWindow 不绘制，
   不铺白底会在截图里留黑带（真机桌面不受影响，父窗体白底自然露出）。

## 决策 5：开发期预览验证链（免 UAC）

- `src/gui/build-preview.cmd`：csc `/main:VpsHotspotV3.PreviewHarness` + `preview.manifest`（asInvoker）→ 不弹 UAC。
- `preview/PreviewHarness.cs`：模式 `main [pri|sec]` / `settings` / `adv` / `keys` / `diag [sec]`；
  pri/sec 用 Manual 定位保证主/副屏确定性验证（CenterScreen 跟随鼠标不可控）。
- `preview/capture.ps1`：PrintWindow(flags=2, PW_RENDERFULLCONTENT) + GetWindowRect 存 PNG，只截窗口不截桌面。
- `preview/dump-manifest.ps1`：LoadLibraryEx + FindResource(RT_MANIFEST) 复核内嵌 manifest。
- 截图种子 `preview/bin/state/result.json` 仅含 RFC5737 文档 IP（203.0.113.7 / 198.51.100.2），gitignore 排除。
- 重建前必须 `Stop-Process -Name VPS-Hotspot-V3-Preview`，否则 csc CS0016 文件锁。

## 验证记录

| 项 | 结果 |
|---|---|
| 引擎单元测试（V3 副本） | **67/67 通过**，0 失败（无需管理员、不联网、不改系统） |
| 引擎 `-Check` 非管理员实跑 | exit 0；`check-result.json` Status=NotReady；Items：Admin=False、Config=False（无 config.json）、Core=False、WiFiAdapter=True（3 个 Wi-Fi 适配器）；注意 `-Check` 写 **check-result.json** 且入口 `Out-Null` 吞 stdout（GUI 读文件，设计如此） |
| 内嵌 manifest | dump-manifest 复核：preview=asInvoker+System；正式=requireAdministrator+System |
| DPI diag（副屏放置） | 全源一致 168；Client 1890×1435 稳定（POST/POST2） |
| 主界面截图（主屏 175%） | `docs/preview-main.png` 1914×1499，目检无裁切、白卡干净、底栏链接齐全 |
| 主界面截图（副屏 100% 放置） | `docs/preview-main-sec.png` 1914×1499，与主屏渲染一致、无裁切 |
| 设置-基础 / 高级 / 密钥工具 | `docs/preview-settings.png` / `preview-adv.png` / `preview-keys.png` 1179×1324；高级页 11 行参数+镜像多行框+IPv6 复选框完整；密钥页按钮顶置无悬空空白；标签条纯白+下划线强调（像素采样右缘 FFFFFF 至窗框） |
| 正式构建 | `src/gui/build.cmd` → `dist/VPS-Hotspot-V3.exe`（见下） |
| 发行 zip | `release/VPS-Hotspot-V3-v3.0.0.zip`，条目复核不含 core/、不含 config.json/mihomo.yaml |

## 交付物

- `release/VPS-Hotspot-V3-v3.0.0.zip`：VPS-Hotspot-V3.exe、VPS-Hotspot-V3.exe.config、config.example.json、README.txt、engine\
- 源码：`src/gui/VpsHotspotV3.cs`、`src/gui/build.cmd`、`src/gui/build-preview.cmd`、`src/gui/preview/*`（开发工具）
- 文档：根 README.md、src/gui/README.txt、docs/wiki/*（名称适配+V3 界面章节）、本计划文档
- 截图：docs/preview-main.png / preview-main-sec.png / preview-settings.png / preview-adv.png / preview-keys.png

## 仍需用户真机验证

1. 双击 `VPS-Hotspot-V3.exe` 的 UAC 弹窗与首启（正式 manifest 为 requireAdministrator，预览链无法覆盖）；
2. 完整会话：手机连热点 → 三站出口 IP == 期望出口；关闭后系统改动复原；
3. VPS 端加 Peer（用密钥工具生成的 Peer 片段）后握手成功；
4. 副屏 100% 上窗口物理尺寸偏大的主观接受度（System-aware 的已知 trade-off）；
5. 与 V2 残留的接管/清理（若本机曾有 V2 会话残留）。

## 工具坑备忘（本次新增）

- `TabControl.Controls.Add` 只接受 TabPage；盖板/装饰控件须挂窗体或改用 Region。
- PMv2 下 WinForms 4.8 的 GDI 渲染 DPI ≠ GetDpiForWindow；多缩放多屏要"布局==渲染"只能 System-aware。
- PrintWindow 不绘制窗口 Region 排除区 → 截图脚本先铺与窗体同色底。
- 引擎 `-Check` 的产物是 `state/check-result.json`（不是 result.json），入口 `| Out-Null` 无 stdout 属设计。