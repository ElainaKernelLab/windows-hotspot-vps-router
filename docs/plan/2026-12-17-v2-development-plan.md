# VPS 热点开关 V2（公开版）开发计划

> 任务设计流程与实施记录。V1（个人定制版）已交付验收；本文档覆盖公开版 V2 的全部任务分解。
> 状态标记：✅ 已完成 · 🔄 进行中 · ⬜ 待办（依赖用户真机验证）

**目标**：把 V1 验证过的“手机 → Windows 热点 → mihomo TUN → WireGuard → VPS”链路，
做成不依赖作者个人环境、可开箱部署、可发布到 GitHub 的公开版。

**架构**：图形界面 EXE（C#/WinForms，管理员权限）只做编排；真正的工作由参数化
PowerShell 引擎完成（部署/开启/关闭/状态/检查/卸载）；mihomo 核心由一键部署自动下载。

**约束**（全程遵守）：

- 不携带任何真实密钥、订阅链接、作者 VPS 信息；文档只用占位符；
- 不改动 V1 目录与产物；V2 使用独立标识（端口 17898/15354、TUN `VPS-Hotspot-V2-TUN`、
  防火墙组 `VPS-Hotspot-V2-FailClose`）；
- PowerShell 5.1 兼容 + 严格模式；源码文件一律 UTF-8 带 BOM（中文必需）；
- C# 限制在 C# 5 语法（.NET Framework 4.8 自带 csc，无需 Visual Studio）；
- C 盘空间紧张：全部产物放 D 盘。

---

## 任务 1：仓库骨架与配置模板

**文件**：`config.example.json`、`.gitignore`、`LICENSE`（MIT）

- [x] config.example.json：hotspot / wireguard / egress / advanced 四段，字段与默认值同引擎一致
- [x] .gitignore：config.json、core/、runtime/、state/、logs/、*.log（无斜杠模式，任意层级生效）
- [x] LICENSE：MIT 占位（作者名可按需修改）

**验收**：`git init` 后 `git status` 不出现 config.json / runtime / state / logs。

---

## 任务 2：参数化引擎（核心）

**文件**：`src/engine/vps-hotspot-engine.ps1`（约 950 行）

入口参数：`-Library -Deploy -Start -Stop -Status -Check -Uninstall [-RemoveConfig] [-RemoveCore] -AppRoot <path>`

- [x] 路径与常量：全部基于 AppRoot 派生；标识符与 V1 隔离
- [x] 配置层：默认值合并（Resolve-VpsHotspotConfig）、严格校验（Assert-VpsHotspotConfigValid，中文报错）
- [x] 输入校验：IPv4、WireGuard 密钥（base64→32 字节）、CIDR 拆分、端口范围
- [x] 服务器解析：IPv4 直通；域名用系统 DNS 解析（拒绝 IPv6 字面量）
- [x] 核心下载：镜像列表轮询、`{version}` 替换、zip 内 exe 重命名、**断点续传**
  （固定临时目录 + `curl -C -`，失败保留部分文件供下次部署续传）、跨镜像前丢弃残片
- [x] YAML 生成：here-string + `__TOKEN__` 替换，剩余占位符即报错；三条规则顺序固定
  （服务器直连 → 本机探针 → MATCH 隧道）
- [x] 会话开启 9 步（移植 V1 实测流程 + 增强）：
  端点路由 → 启动核心 → 出口预检（必须=期望 IP）→ fail-close 防火墙 → 热点以 TUN 为上游开启 →
  定位热点网卡并禁用会话 ICS → TUN/热点双网卡 IPv4 转发 → IPv6 加固（可配置）→ 终检（ICS=0）
- [x] 会话关闭：按快照恢复转发/IPv6、停热点、杀核心（路径匹配防误杀）、撤路由、撤防火墙
- [x] 无状态兜底清理（Invoke-VpsHotspotSweep）：状态文件丢失也能清残留
- [x] -Check：无管理员也可运行，输出分项 JSON（Admin/Config/Core/WiFi/端口/会话）
- [x] 修复：无配置时 `-Check` 未初始化变量导致的严格模式报错（测试第 11 节固化）

---

## 任务 3：引擎单元测试（TDD 风格）

**文件**：`src/engine/test-vps-hotspot-engine.ps1`

原则：不需要管理员、不联网、不改系统；`-Library -AppRoot <临时目录>` 点源引擎。

- [x] 12 个测试节、67 项断言全部通过：
  1. 出口判定（一致/不一致/空/非 IP）
  2. 会话策略（隧道可用→WireGuard；不可用→Stop 不回退）
  3. 监控策略（核心/出口/热点三条件）
  4. IPv4 与 WireGuard 密钥校验
  5. 隧道地址拆分
  6. 服务器地址解析（IPv4 直通、IPv6 拒绝）
  7. 配置合并与默认值
  8. 配置校验拒绝场景（SSID 空/密码短/公钥错/出口非 IP/端口越界）
  9. YAML 生成（端口、TUN 名、密钥、DNS 劫持、三规则、无残留占位符、可选强制网卡）
  10. 规则顺序（写入 YAML 的顺序不得改变）
  11. `-Check` 无配置场景不抛错且返回 NotReady
  12. 核心残留文件可用性判定（版本标记一致/缺失/不符、无残留、版本号为空）
- [x] 退出码 0/1，可直接进 CI

---

## 任务 4：图形界面（设置窗口 = “用户输入的窗口”）

**文件**：`src/gui/VpsHotspotV2.cs`

- [x] 主窗口：状态区（会话/核心/热点/手机出口/电脑直连/期望出口/ICS/核心文件/配置/最近检查）、
  日志区、按钮（一键部署/设置/开启/关闭/刷新）、自动刷新 1.5s（只读，绝不自动开关）、
  开启确认框（提示电脑流量也走 VPS）、卸载三连确认
- [x] 设置窗口三页签：
  - 基础：SSID/密码（掩码+显示开关）、服务器、端口、服务器公钥、客户端私钥（掩码+显示开关）、
    隧道地址、期望出口、探测地址；保存前全量校验（含密钥 32 字节校验）
  - 高级：DNS/MTU/保活/强制网卡/网关/网段/TUN 名与地址/端口/核心版本/镜像列表/IPv6 加固
  - 密钥工具：wireguard.exe 一键生成密钥对（未安装时给 VPS 生成指引）、
    VPS Peer 片段生成与复制
- [x] CLI 模式：`--status/--check/--deploy/--start/--stop/--uninstall`（无人值守排障用），
  输出写 `state\cli-output.txt`
- [x] 防死锁：引擎经 `cmd /c powershell ... > 临时文件 2>&1` 执行（避免管道继承死锁），
  10 分钟超时 taskkill；输出解码兼容 UTF-16/UTF-8/GBK
- [x] 高 DPI：manifest + app.config 双声明 PerMonitorV2；AutoScaleMode.Dpi；200% 缩放下验证过同类布局
- [x] 修复：SettingsForm 字段在非构造函数赋值导致 readonly 编译错误；AddField 重复添加控件；
  AddShowCheck 未挂载复选框；`Program.Root` 前缀缺失；`out` 变量未初始化

---

## 任务 5：构建与发行包

**文件**：`src/gui/app.manifest`、`app.config`、`build.cmd`、`make-icon.ps1`、`README.txt`、
`scripts/make-release.ps1`

- [x] manifest：requireAdministrator + PerMonitorV2（沿用 V1 实测格式）
- [x] make-icon.ps1：默认程序化绘制（圆角渐变 + Wi-Fi 弧形）；支持 `-Source <png>` 改用指定图片
  （2026-12-17 已换为用户提供的角色立绘 icon-original.png），256 PNG + 48/32/16 BMP 条目
- [x] build.cmd：.NET Framework 4.8 csc 编译 winexe、组装 dist
  （exe + exe.config + engine\ + config.example.json + README.txt）
- [x] make-release.ps1：dist → release\VPS-Hotspot-V2-v1.0.0.zip；
  **打包前硬校验**：dist 中不得存在 config.json / mihomo.yaml；core\ 不进入 zip
- [x] 构建通过（csc 0 错误 0 警告级别）
- [x] 引擎级 `-Check` 探测通过（非管理员运行，结果 JSON 正确）

---

## 任务 6：wiki 文档与 README

- [x] `docs/wiki/01-概览与架构.md`（组件、会话模式、fail-close、数据流、V1/V2 关系）
- [x] `docs/wiki/02-VPS部署指南.md`（WireGuard 安装、wg0.conf 模板占位符、NAT、验收）
- [x] `docs/wiki/03-Windows使用指南.md`（字段表、三步上手、镜像与断点续传、验收三站点）
- [x] `docs/wiki/04-常见问题排障.md`（9 类场景，含 --status/--check 用法）
- [x] `docs/wiki/05-卸载与安全说明.md`（敏感文件清单、系统改动清单、密钥轮换）
- [x] `README.md`（中文为主 + 简短英文简介）

---

## 任务 7：发布前验证与 GitHub 准备

- [x] 密钥扫描：全树无 WireGuard 私钥形状的 base64 串；出现的 IPv4 只有 RFC5737 文档段
      （198.51.100.x / 203.0.113.x）、公共 DNS 与默认网段，无作者 VPS 地址、无订阅链接
- [x] .gitignore 覆盖复核：config.json / core/ / runtime/ / state/ / logs/ 任意层级生效；
      追加 `dist/`（build.cmd 可完整重建）与 `scripts/prefetch-core.ps1`（本机临时脚本，含作者路径）
- [x] 发行 zip 内容复核：5 个条目（exe / exe.config / engine / config.example.json / README.txt），
      无 config.json、无 mihomo.yaml、无 core\
- [x] 生成 release zip（v1.0.0，202 KB）
- [ ] 预留：真机会话验收（见下方“诚实状态”）

---

## 诚实状态（发布前须知）

| 项 | 状态 |
|---|---|
| 引擎单元测试 | ✅ 67/67 通过（无管理员、无网络） |
| 引擎 `-Check` 探测 | ✅ 通过（本机，非管理员） |
| 核心下载逻辑 | ✅ 代码级验证 + 断点续传实机验证（网络慢时多次点击可完成） |
| EXE 编译/图标/清单 | ✅ 构建通过 |
| EXE 首次双击（UAC） | ⬜ 待用户本机双击验证（无人值守会话不便代点 UAC） |
| 完整会话（手机连热点出 VPS） | ⬜ 待用户真机验收（V1 同流程已实测通过，V2 为参数化移植） |
| VPS 端 wg0 配置 | ⬜ 用户已有 V1 的 VPS，可直接复用其 Peer（新增一个客户端 Peer 即可） |

## GitHub 发布记录

仓库：<https://github.com/ElainaKernelLab/windows-hotspot-vps-router>（公开，MIT）

首次提交 `8feafe4` 已推送 `main`，共 23 个文件：源码（`src/`）、构建脚本（`scripts/make-release.ps1`）、
wiki 与开发计划（`docs/`）、配置模板、README、LICENSE，以及发行包
`release/VPS-Hotspot-V2-v1.0.0.zip`（202 KB，可直接下载解压）。

不入库的内容：`dist/`（build.cmd 可完整重建）、`scripts/prefetch-core.ps1`（本机临时验证脚本）、
以及 .gitignore 原有的 config.json / core/ / runtime/ / state/ / logs/。

后续更新流程：改动 → `git add` → 提交 → `git push`；发行包变更时同步更新 README 的下载链接。
