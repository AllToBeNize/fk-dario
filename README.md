# JustCode

个人多设备智能开发网关。同一位账号持有人从自己的多台 **工作机** 进入会话。**开发机** 运行 Claude Code，工作机保留源码、执行文件操作和编译。两端由 SSH 连接。

工作机只需一个 JustCode 客户端。连接开发机、日常开发和管理中心共用同一个窗口，无需另装 Manager。管理操作单独验证身份，开发机上的网关仍独立运行。

JustCode 不对外提供模型中转服务。实现功能前先按 [AGENTS.md](AGENTS.md) 核对最新 Claude 使用规则，并记录结论。

## 0.6.24 连接验证与无需选择项目

0.6.24 修复 SSH 断开后释放输入流导致的异常，并移除重复的工具心跳读取。已完成新工作机授权与真实终端、MCP 回连验证；详细范围见[实机联调记录](docs/workstation-access.md#独立维护与实机联调0624)。

日常会话不再要求选择项目。工作机文件工具接受 `D:/Code/app.cs` 这样的本机绝对路径，访问范围为当前 Windows 用户可访问的本机磁盘；文本过滤、链接检查及大小上限仍有效。`glob` / `grep` 的 `path` 可指定本机目录并返回绝对路径；`run_command` 新增可选 `working_directory`，不指定时在 Windows 用户主目录运行。

首次仍需在设置中核对服务器指纹，分别准备并通过独立维护授权终端公钥和工具公钥。新版使用独立的工作机授权范围，不覆盖或复用旧项目授权；更新程序不会自动修改服务器配置。启动失败会显示实际缺项。使用与验证见[工作机访问说明](docs/workstation-access.md)。

## 会话与本地工具

**界面更新：** 直接在新对话页输入消息即可创建并连接，模型、强度和权限在输入框底栏选择，项目可选。终端里的本机路径和网址可点击打开。下文的「新建会话 / 继续所选会话」按钮和「会话设置」已由此取代，详见[会话界面](docs/session-ui.md)。

使用 `JustCode.exe --tools` 进入日常会话，不自动登录管理账户。设置页（齿轮）集中管理 SSH 连接、工作机访问范围、终端公钥和工具回连；会话页只保留会话列表与「新建会话 / 继续所选会话」。点击「新建会话」会自动连接工具通道并在主窗口右侧的会话区域嵌入 Claude 终端，不再打开第二个窗口；模型、推理强度和权限模式等放在可展开的会话设置中，新会话默认使用「全部允许」。终端下方提供消息输入区和发送按钮：默认焦点在输入区，Enter 发送、Shift+Enter 换行，内容经当前 SSH 会话发送到远端终端；点击上方终端后键盘输入直接进入终端。工具请求真正并发执行，Claude 可以同时读取多个文件、检索项目或运行多个命令，回复由写锁依次写回，不再因并发请求断开 MCP 通道；需要选择本机文件或写入工作机文件时仍会串行处理。会话运行期间关闭主窗口只会最小化并保持会话，点终端顶部「结束会话」才会结束远程会话。步骤与边界见[终端入口部署](docs/terminal-entry.md)。新版 XFCE 桌面顶栏的「会话」可填入限定的启动参数、恢复和模型选择命令，回车由本人确认。

工具回连为独立的工作机工具原型，需预置服务端授权，不能使用诊断身份或管理密码。支持文本读取（按行，单次最多 2000 行和 64 KiB）、单文件替换（可选 `replace_all`）、新建、`glob`/`grep` 只读检索和本地 PowerShell 命令。本地工具是否允许调用由 Claude Code 自己的权限系统决定，JustCode 不再追加二次确认；命令在工作机以当前 Windows 用户权限运行。会话权限模式提供「手动确认」「计划模式」「全部允许」；三种模式共用同一套启动参数，只在 `--permission-mode` 上不同，都不传 `--restricted`，并且仍保留 `--tools "" --strict-mcp-config`（已连工具时加 `--mcp-config`）。启动参数禁用服务器端内置工具，通过反向 MCP 提供本地工具；不向 Claude 开放服务器上的 Bash、文件读取或写入。实际版本仍需核对内置 Artifacts 等例外，不能据此认定服务器完全隔离。由于已取消 `--restricted`，服务器 CLI 账户的用户设置、hooks 与 plugins 可能加载，使用前必须确认该账户没有自定义可执行配置。参见[功能边界、验证与交接](docs/tool-link.md)。

## 先测试 VPS 初始化

Windows x64 运行发布目录下的 `JustCode.exe`。独立 SSH 管理连接负责维护；工作机诊断连接仅核对版本。详细要求见 [VPS 初始化说明](docs/vps-setup.md)。

1. 在齿轮页填入自有 Ubuntu Server 22.04 或 24.04 LTS 的 SSH 入口地址和端口。入口与出网地址不同时，还可填预期公网出口。点「保存地址」只在当前 Windows 用户下加密记住这些值。点「测试 SSH」，在服务商独立控制台核对指纹。管理员凭据只在本机填写。在私人电脑上可选「记住密码」，SSH 登录成功后加密保存地址和密码，下次正常启动时自动连接一次。
2. 点「连接并检测」，自动测速并选择 SSH 直连或系统代理。核对服务器、实测出口、实际时区和语言。登录前的 SSH 握手耗时单独显示。主窗口与远程桌面顶栏约每 3 秒更新实时延迟、服务器 CPU、内存和根分区磁盘使用率。需要时去扳手页检测出口和 Claude 站点 TLS。切换页面不会自动写入。
3. 核实本人使用地点和服务器所在地均受支持。点「一键配置安全环境」，确认目标账户及变更。程序检查或创建独立普通账户、安装或复查官方 APT 稳定版、为这台工作机登记只读公钥并验证。时区、语言、桌面、Chrome、Git、tmux 和路由仍单独配置。仅需系统与桌面环境时，逐行创建工作账户、设置时区和系统语言，再展开「可选组件」安装 XFCE 和 Chrome，可跳过 Claude Code。
4. 点最上面的「日常会话」图标，确认断开管理连接。再点「验证工作机通道」，用本机专用密钥独立核对版本。只有完成设备、项目和终端隔离验证后才能开放日常会话。首次本人登录和计费另行验证。

### 通过 SSH 打开远程桌面

管理员登录后，在「VPS 配置」页面找到「XFCE 远程桌面」。先安装 XFCE 与独立普通账户，再点「安装组件」和「打开桌面」。两端都无需开放 VNC、RDP 或浏览器端口，查看器使用本机 WebView2。0.6.9 桌面已连接时，点 × 或「收起」会最小化并保持连接。「结束桌面」会关闭临时桌面，请先保存工作。断网或退出进程仍可能中止会话。桌面属于独立维护操作，不能从日常身份进入。详情见[远程桌面](docs/vps-setup.md#通过-ssh-打开远程桌面)。

桌面顶部的「剪贴板」默认双向传输纯文本。可选「本机 → VPS」或「关闭」，客户端会记住选择。只有在远程桌面中按复制、剪切或粘贴快捷键时才共享，单次最多 128 KiB。

## 离线交互原型

用浏览器打开 [prototype/index.html](prototype/index.html)。单文件离线运行，刷新后重置。无需真实账号，勿输入真实凭证。图标来自 Lucide，许可随页面内嵌。

### 首次连接

1. 页面默认选中「主开发机」。直接点击「连接」即可体验默认配置，或打开「高级设置」查看 SSH 地址、端口、用户名和身份验证。无需先打开管理中心。
2. 在高级设置里使用预填的示例账号 `justcode`、第一把示例密钥或 SSH Agent。点击「测试连接」，勾选已核对模拟指纹，点「继续验证」。看到「双向正常」后可打开管理中心，检查本机此时还未登记。
3. 点击「保存并连接」。程序验证开发机指纹、工作机 SSH 身份和反向工具回连，全部通过后自动登记并进入会话。快速连接同样执行三项检查。点击会话顶部的「双向正常 → 重新连接」可复用本页内已确认的配置。
4. 在连接页或会话侧栏打开「管理中心」，点「模拟验证并进入」。可查看工作机最近一次检查结果、撤销或恢复授权。关闭后回到原页面。恢复授权后仍须重新连接。

演示默认使用 `192.0.2.10` 和 `192.0.2.11`。也可输入 `192.0.2.25` 或 `dev.example.test` 等示例地址。切换地址或端口要重新确认指纹。右上角可模拟正向失败、反向失败、指纹变化、密钥失败或回连身份不符。失败时不登记新设备，切回「正常连接」可重试。

**准备网关会话联调前**，先完成[验证计划](docs/validation.md)中的 G0。当前 HTML 不连接真实服务器，没有安装、部署、SSH 或 Claude 调用能力。日常会话要求独立维护流程提前授权每台工作机的 SSH 公钥并配置受限入口。自动登记不会替你开通服务器登录权限。

### 体验会话

1. 在背包优化会话中切换「查看原文」，选择方案后确认。用「用量统计」查看当前会话与项目汇总。
2. 点击左下角身份，切换另一位成员，检查项目及搜索结果的变化。
3. 在「管理中心」查看项目和用量，选择事由后只读查看会话，再到「审计」查看记录。可在「网络策略」试用模拟配置，在「网关设置」选择入口。
4. 在输入区点「发送前检查」载入虚构凭证样例，再尝试发送。

页面内置全部演示数据和预设译文，成员与管理员视图用于演示可扩展的权限边界，不代表多人共用个人订阅。未连接真实模型、SSH 或后台，没有实现真实鉴权、自动翻译或计费。

## 设计索引

| 文档 | 内容 |
| --- | --- |
| [产品需求](docs/requirements.md) | 使用流程、优先级、失败处理和命令草案 |
| [终端入口部署](docs/terminal-entry.md) | 先仅对话连上官方 Claude Code：独立维护安装、终端公钥、验证与撤销 |
| [安装与受限通道](docs/secure-setup.md) | 一键配置、设备授权范围、验证与撤销 |
| [UI 设计与验收规范](docs/ui-design.md) | 图标导航、单页设置、操作反馈、错误恢复与可用性检查 |
| [网关与权限](docs/gateway.md) | 用户隔离、管理边界、入口和出口、消息检查与模型接入 |
| [系统架构](docs/architecture.md) | SSH、会话事件、工作机工具与操作恢复 |
| [验证计划](docs/validation.md) | 原型次序与验收条件 |
| [开发规则](AGENTS.md) · [Claude 交接入口](CLAUDE.md) | 开发约束及交接注意事项 |

## 关键约束

- **开发机**优先验证 Ubuntu LTS，其他 Linux 发行版按兼容性测试结果支持。统一管理网络入口和出口。日常客户端仅能使用受限会话和状态接口，不能修改开发机配置。
- **工作机**首选 Windows。项目操作仅在当前用户明确绑定的工作区执行。管理视图可汇总已授权设备的项目和会话，不能替另一台工作机批准操作。
- **身份**默认一位账号持有人，每台工作机独立注册。项目、会话、工具连接和审批都绑定具体工作机。多人权限是独立扩展。
- **数据**项目不整仓上传，必要的代码片段和工具输出仍可能进入模型上下文与会话记录。启用扩展模式前应向成员说明管理员的查看范围。

VPS 初始化、受限终端入口和工具回环已在自有 VPS 部署，并且已经验证到真实 SSH 回连与官方 Claude Code 终端画面。真实 Claude 模型请求、账号权限行为和实际使用仍由账号持有人本人操作核对；JustCode 不代登录、不自动发送模型请求。管理中心仍为离线原型。网关下一步先用两台模拟工作机和模拟工具验证隔离，再扩展多人授权。未确认认证方式、费用及权限边界前不进行真实调用。

## 实现前检查记录

2026-12-31 · 本机工具真并发与原生检索 · 同一账号持有人在自己的工作机上通过 JustCode 反向工具通道使用服务器上的官方 Claude Code。沿用并复核同日官方依据：[个人条款](https://www.anthropic.com/legal/consumer-terms)、[使用政策](https://www.anthropic.com/legal/aup)、[Claude Code 合规说明](https://code.claude.com/docs/en/legal-and-compliance)、[登录说明](https://support.claude.com/en/articles/13189465-log-in-to-your-claude-account)、[CLI 参考](https://code.claude.com/docs/en/cli-reference)、[MCP](https://code.claude.com/docs/en/mcp)、[权限模式](https://code.claude.com/docs/en/permission-modes)与[数据使用](https://code.claude.com/docs/en/data-usage)。结论与限制：工作机 MCP 请求最多 32 个在途并发执行，回复由写锁依次写回，不再限制生命周期内的调用总数；request_text 文件选择界面和本地文件写入分别串行，操作记录加锁。新增只读 glob、grep 和 edit_text 的 replace_all；按行读取上限提高到 2000 行、64 KiB，编辑和新建文本上限提高到 64 KiB。搜索只返回项目白名单源码/文档的路径或匹配行，跳过隐藏、链接和构建目录，疑似敏感匹配行以占位符返回。服务器仍传 `--tools "" --strict-mcp-config`，不开放 VPS 内置文件或命令工具；本地命令仍以当前 Windows 用户权限运行并可联网，读取内容、检索结果和命令输出会进入官方会话上下文。未新增模型服务、登录代管、凭据、转售或请求中转。验证方法：ToolChecks 以 300 个并发请求、32 并发屏障和在途重复 ID 验证并发与长会话，覆盖 glob/grep 边界、replace_all、64 KiB 按行读取、本地编辑和命令；SSH 回环的 pipeline 场景用双请求屏障确认真正并行；Node、Python 与客户端自检回归；未自动发送真实 Claude 模型请求。

2026-12-31 · 统一会话启动参数 · 同一账号持有人在自己的工作机上，通过 JustCode 反向工具通道使用服务器上的官方 Claude Code。手动确认、计划模式、全部允许三种模式共用一套启动参数，只按模式传 `--permission-mode default|plan|bypassPermissions`；全部模式都不传 `--restricted`，均传 `--tools "" --strict-mcp-config`，并在已连接工具时传 `--mcp-config`。服务器内置文件与命令工具禁用，MCP 只保留预置的 JustCode。已复核[个人条款](https://www.anthropic.com/legal/consumer-terms)、[使用政策](https://www.anthropic.com/legal/aup)、[Claude Code 合规说明](https://code.claude.com/docs/en/legal-and-compliance)、[权限模式](https://code.claude.com/docs/en/permission-modes)、[CLI 参考](https://code.claude.com/docs/en/cli-reference)、[MCP](https://code.claude.com/docs/en/mcp)与[数据使用](https://code.claude.com/docs/en/data-usage)。结论与限制：不再传 `--restricted`，可能加载服务器 CLI 账户的用户、项目、本地设置与 hooks/plugins，账户必须保持干净，否则可能执行服务器侧代码；不是操作系统沙箱，本地命令仍以 Windows 用户权限执行并可联网。验证方法：WSL 终端参数测试（default/plan/bypass 均无 restricted；bypass 含 bypassPermissions；含 tools 空列表与 strict-mcp；mcp-config 指向预置文件）、查看器白名单、会话模式映射和本机自检；真实 Claude Code 的权限行为仍需实际核对。

2026-12-31 · 工作机本地工具（权限跟随 Claude） · 同一账号持有人通过 JustCode 反向工具通道，让服务器上的官方 Claude Code 在工作机项目目录执行读取、编辑、新建和 PowerShell 命令。已复核[个人条款](https://www.anthropic.com/legal/consumer-terms)、[使用政策](https://www.anthropic.com/legal/aup)、[Claude Code 合规说明](https://code.claude.com/docs/en/legal-and-compliance)、[登录说明](https://support.claude.com/en/articles/13189465-log-in-to-your-claude-account)、[支持地区](https://www.anthropic.com/legal/supported-regions)、[CLI 参考](https://code.claude.com/docs/en/cli-reference)、[MCP](https://code.claude.com/docs/en/mcp)与[数据使用](https://code.claude.com/docs/en/data-usage)。结论与限制：本地工具只在 Claude Code 自己的权限提示或权限模式允许后到达，JustCode 不再追加二次确认或独立的全权限开关；服务器端继续以受限 CLI 启动，不向模型提供服务器文件或命令工具。本地读写和命令以当前 Windows 用户权限执行，命令输出会进入官方会话上下文，不再承诺只读、逐次确认或防数据泄漏；不代登录、不调用 API、不发送凭据。不能保证本地命令不会主动联网访问其他机器；需要严格隔离时另用独立 Windows 账户、虚拟机或网络策略。验证方法：本地命令测试覆盖工作目录、中文输出、超时和操作记录；本地编辑测试覆盖版本、路径、链接、BOM/CRLF 和编码；SSH 回环覆盖工具清单、只读标注与请求路由；客户端自检覆盖本地工具直接执行。

2026-12-31 · 工作机单文件编辑 · 同一账号持有人在自己的工作机上，经 JustCode 反向工具通道，由服务器上的官方 Claude Code 请求修改选定项目文本文件或新建一个文本文件。已复核[个人条款](https://www.anthropic.com/legal/consumer-terms)、[使用政策](https://www.anthropic.com/legal/aup)、[Claude Code 合规说明](https://code.claude.com/docs/en/legal-and-compliance)、[登录说明](https://support.claude.com/en/articles/13189465-log-in-to-your-claude-account)、[支持地区](https://www.anthropic.com/legal/supported-regions)、[CLI 参考](https://code.claude.com/docs/en/cli-reference)、[MCP](https://code.claude.com/docs/en/mcp)与[数据使用](https://code.claude.com/docs/en/data-usage)。服务器只发送路径、要替换的原文片段和新文本；工作机直接准备并写入，写入前校验版本。是否调用该工具由 Claude Code 权限控制，JustCode 不再显示本地二次确认。路径越界、链接、敏感文件名、重复匹配、混合换行和写入前文件变化都不会写入；不发送额外文件正文。改写后的项目文件可能按本人官方会话设置进入模型上下文和历史。操作记录只保存时间、项目标识、相对路径、结果与哈希，不保存正文或凭据。离线测试覆盖修改、新建、版本变化、路径与链接、BOM/CRLF 和操作记录。

2026-12-30 · 单项安装与服务端状态复查 · 本人通过独立维护入口配置自有 VPS。已复核[个人条款](https://www.anthropic.com/legal/consumer-terms)、[使用政策](https://www.anthropic.com/legal/aup)、[Claude Code 合规说明](https://code.claude.com/docs/en/legal-and-compliance)、[登录规则](https://support.claude.com/en/articles/13189465-log-in-to-your-claude-account)、[支持地区](https://www.anthropic.com/legal/supported-regions)、[安装说明](https://code.claude.com/docs/en/setup)、[网络说明](https://code.claude.com/docs/en/network-config)与[数据使用](https://code.claude.com/docs/en/data-usage)。每次操作限一项和所需的系统依赖。检查已安装包及工作账户配置是否匹配，只回传状态和版本。官方 Claude Code 安装前单独确认使用地区，不代登录、不读取认证信息或会话、不发模型请求、不新增外部接收方。用离线测试核对单项边界、账号变更、已安装复查、失败重查及 SSH 会话复用。

2026-12-30 · VPS 初始化界面与结果复查 · 仍为本人在独立维护入口配置自有 VPS。实现前核对[个人条款](https://www.anthropic.com/legal/consumer-terms)、[使用政策](https://www.anthropic.com/legal/aup)、[Claude Code 合规说明](https://code.claude.com/docs/en/legal-and-compliance)、[登录说明](https://support.claude.com/en/articles/13189465-log-in-to-your-claude-account)、[支持地区](https://www.anthropic.com/legal/supported-regions)、[安装说明](https://code.claude.com/docs/en/setup)、[网络说明](https://code.claude.com/docs/en/network-config)和[数据使用](https://code.claude.com/docs/en/data-usage)。只补充当前 SSH 会话中的系统、已安装包、地区与配置复查结果。既有定位服务不增加请求，不登录 Claude、不调用模型、不读取会话、不改变地区或计费条件。地址与检测结果仅在本次窗口显示。验证待连接、定位关闭或失败、配置预览、已复查和中断状态，使用合成数据做本机布局测试。

2026-12-30 · VPS 入口、出口与网络诊断 · 本人维护自己的 VPS。在实现前重新核对[个人条款](https://www.anthropic.com/legal/consumer-terms)、[使用政策](https://www.anthropic.com/legal/aup)、[Claude Code 合规说明](https://code.claude.com/docs/en/legal-and-compliance)、[登录要求](https://support.claude.com/en/articles/13189465-log-in-to-your-claude-account)、[支持地区](https://www.anthropic.com/legal/supported-regions)、[网络说明](https://code.claude.com/docs/en/network-config)、[API 地址](https://platform.claude.com/docs/en/api/overview)和[安装说明](https://code.claude.com/docs/en/setup)。只读 SSH 入口信息。用户主动检测时，VPS 向 [IPQuery](https://ipquery.io/docs) 查询自身出口的网络标记，沿实际网络验证固定官方域名的 TLS 证书，不请求模型、网页内容或账号接口。对端可见连接来源，无凭据、项目、对话、模型费用或原始响应留存。评分与 TLS 均不代表 Claude 授权或地区合规。独立维护模式仅可选择自有网卡已分配的地址，临时限定指定普通账户的 IPv4 首选源地址，显式应用并复核，失败撤回。禁止用作规避服务限制、代理或自动选线。用离线数据验证入口、地址归属、异常响应、证书失败、独立确认和还原。Git 忽略规则仅涉及本地文件管理。

2026-12-30 · VPS 地区检测备用服务 · 沿用下方首次初始化的个人、独立维护模式。已复核 [ipapi](https://ipapi.co/api/) 和 [IPWhois](https://ipwhois.io/documentation) 的当前 IP 查询、区域代码与时区字段。开启定位时，主服务失败后允许 VPS 向备用服务查询自己的出口，两者只接收 HTTPS 请求及其网络元数据，不携带管理地址、凭据、项目或对话。关闭时两者均不调用，不改变 Claude 身份、使用地区、路由或计费。用模拟响应验证停用、超时、备用服务与未知地区。

2026-12-30 · VPS 首次初始化（独立维护流程）· 本人管理自己的 Ubuntu VPS。核对[个人服务条款](https://www.anthropic.com/legal/consumer-terms)、[使用政策](https://www.anthropic.com/legal/aup)、[Claude Code 合规说明](https://code.claude.com/docs/en/legal-and-compliance)、[登录规则](https://support.claude.com/en/articles/13189465-log-in-to-your-claude-account)、[支持地区](https://www.anthropic.com/legal/supported-regions)、[安装说明](https://code.claude.com/docs/en/setup#install-with-linux-package-managers)和[数据使用](https://code.claude.com/docs/en/data-usage)。仅通过独立维护身份检测与配置系统。可选由 VPS 请求 [ipapi](https://ipapi.co/api/) 查询自身出口 IP 所在地区，结果只用于时区、语言与输入法。定位、系统语言和时区不能代表账号或实际使用地区符合要求。安装官方稳定版前须由持有人确认实际使用地点及部署地点符合支持条件。APT 访问软件源及官方签名密钥，校验指纹并核验安装版本。工具不代登录、不读取 Claude 凭证、不发模型请求、不传项目或对话，不启用代理或改变网络出口。真实登录与计费按本人选择的官方方式另行核对。检查地区映射、手动覆盖、只读探测、重复执行、错误中止和部署后复查。

2026-12-30 · SSH 双向验证后自动登记 · 本人多设备离线原型。已核对[个人服务条款](https://www.anthropic.com/legal/consumer-terms)、[使用政策](https://www.anthropic.com/legal/aup)、[Claude Code 合规说明](https://code.claude.com/docs/en/legal-and-compliance)、[登录说明](https://support.claude.com/en/articles/13189465-log-in-to-your-claude-account)、[支持地区](https://www.anthropic.com/supported-countries)及 [OpenSSH 身份验证](https://man.openbsd.org/ssh.1)和[转发行为](https://man.openbsd.org/ssh_config.5#ExitOnForwardFailure)。仅模拟已获许可的独立工作机公钥、主机指纹及工具回连，不读真实凭证、连接 VPS、调用模型、计费或外发数据。验证首次确认、双向成功才登记、单向失败、撤销、重新连接与设备隔离。真实联调仍须先通过 G0，再核对实际地点、身份、授权、计费与数据接收范围。

2026-12-30 · 工作机的开发机入口配置原型 · 个人多设备离线演示。对照 [Claude Code 合规说明](https://code.claude.com/docs/en/legal-and-compliance)、[个人服务条款](https://www.anthropic.com/legal/consumer-terms) 和 [使用政策](https://www.anthropic.com/legal/aup)。本次只实现本地界面，不涉及 Claude 认证、模型调用、计费、网络路由或数据外发。SSH 身份与主机指纹均采用虚构样例，流程参考 [OpenSSH 主机验证](https://man.openbsd.org/ssh.1)。验收时检查网络请求、表单校验、指纹变更阻断与密钥失败状态。真实连接需另行检查。


2026-12-30 · 客户端内置管理中心 · 个人多设备离线演示。已核对[个人服务条款](https://www.anthropic.com/legal/consumer-terms)、[使用政策](https://www.anthropic.com/legal/aup)、[Claude Code 合规说明](https://code.claude.com/docs/en/legal-and-compliance)及[多设备登录说明](https://support.claude.com/en/articles/13189465-log-in-to-your-claude-account)。本次仅合并本地界面，使用模拟管理验证和虚构设备数据，不涉及 Claude 登录、模型调用、计费、网络连接或数据外发。验证两个入口、退出管理后的身份与草稿、单设备撤销和只读审计。实际管理授权与远端部署仍需独立核验。
