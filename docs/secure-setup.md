# 安装与受限通道

## 实现前检查

2026-12-30 ｜ 0.6.8，私人工作机启动时重连已记住的 VPS 管理账户、区分两种耗时并显示根分区用量。已核对[个人条款](https://www.anthropic.com/legal/consumer-terms)、[使用政策](https://www.anthropic.com/legal/aup)、[合规说明](https://code.claude.com/docs/en/legal-and-compliance)、[登录说明](https://support.claude.com/en/articles/13189465-log-in-to-your-claude-account)、[支持地区](https://www.anthropic.com/legal/supported-regions)、[网络说明](https://code.claude.com/docs/en/network-config)和 [Windows 加密存储](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.protecteddata)。仅复用本人授权保存的 SSH 凭据与信任记录，沿用入口测速及地区选项。允许一次只读检测，禁止自动批准指纹、打开桌面或重放维护变更。磁盘只读取根文件系统汇总值。无 Claude 登录、令牌、模型请求、计费或项目数据传输，不改变地区或网络资格。

重开客户端仍需点击连接，两处毫秒读数容易混淆，磁盘仅在检测时显示可用容量。启动时校验地址、账户与主机指纹，失败后交还手动操作。顶栏显示实时延迟和资源使用率，登录前握手单列。窄窗口优先保留百分比，容量详情放入提示。以模拟账户、SSH 回环、合成布局和已授权客户端启动验证。

2026-12-30 ｜ 0.6.7，个人工作机到本人 VPS 的 SSH 选路与状态显示。已核对[个人条款](https://www.anthropic.com/legal/consumer-terms)、[使用政策](https://www.anthropic.com/legal/aup)、[合规说明](https://code.claude.com/docs/en/legal-and-compliance)、[登录说明](https://support.claude.com/en/articles/13189465-log-in-to-your-claude-account)、[支持地区](https://www.anthropic.com/legal/supported-regions)与[网络说明](https://code.claude.com/docs/en/network-config)。比较的是工作机的 SSH 入口路径，不改变服务器公网出口、Claude 网络、登录、地区资格、用量或计费。无模型访问，不向代理提交代理账户、项目或 Claude 凭据。系统代理可能看到连接来源、入口主机和端口。仅探测用户指定的 SSH 目标，探测不认证、不登记，不一致的主机指纹阻止登录。独立管理连接使用固定只读操作查询 Linux 汇总计数器，不提权、不写配置、不保留历史。日常身份仍只能查询受限版本。

用户需要在配置和桌面中区分连接建立速度、实时交互延迟及主机占用。原页面只给出硬件容量。采用常驻状态栏和单独的握手对比，断开清空、缺测不显示为零。参考 [SafeCode 的入口选择](https://github.com/AllToBeNize/safe-code/blob/f1982aed5504cd058ceb589fbaeaf8092f0460e6/src/SafeCode.Core/SshRoute.cs)、[系统代理规则](https://learn.microsoft.com/en-us/dotnet/api/system.net.http.httpclient.defaultproxy?view=net-9.0)、[SSH.NET](https://sshnet.github.io/SSH.NET/api/Renci.SshNet.ConnectionInfo.html) 和 [Linux 统计口径](https://www.kernel.org/doc/html/latest/filesystems/proc.html)。用合成样本、SSH 回环和后台窗口验证选路、身份、失效、CPU 差分和内存占用。真实检查限已授权的入口和只读状态。

2026-12-30 ｜ 0.6.6，个人独立维护。核对[个人条款](https://www.anthropic.com/legal/consumer-terms)、[使用政策](https://www.anthropic.com/legal/aup)、[合规说明](https://code.claude.com/docs/en/legal-and-compliance)、[登录规则](https://support.claude.com/en/articles/13189465-log-in-to-your-claude-account)、[支持地区](https://www.anthropic.com/legal/supported-regions)、[商标规范](https://www.anthropic.com/legal/trademark-guidelines)和 [CLI 参数](https://code.claude.com/docs/en/cli-reference)。保留现有地区确认，单项安装与一键配置共用普通账户及官方 APT 版本校验。仅检查版本，不能据此判断登录状态。无新增模型访问、凭据处理、收费、数据接收方或服务端口。剪贴板仅在授权的前台操作中请求文本，按方向、次数和时限验证，切换模式取消待处理请求。

会话入口改用原创终端对话图形，保留原位置和可访问名称，避免品牌混淆。使用者应能从核验提示区分安装结果与未知的登录状态。用合成账户和剪贴板事件核对拒绝与成功分支，后台验证导航、窗口尺寸、断开恢复和版本提示。用户和开发机的实际使用地区、登录和费用仍按每次真实接入另行核实。

2026-12-30 ｜ 本人独占的 Windows 工作机和自有 Ubuntu VPS。独立管理入口在明确确认后安装官方 APT 稳定版、创建或复核普通工作账户、登记仅用于状态查询的工作机公钥。工作机直接用自己的私钥验证通道。普通连接只查询版本和绑定信息，不提供终端、命令、代码访问或模型调用。

- 已核对 [个人条款](https://www.anthropic.com/legal/consumer-terms)、[使用政策](https://www.anthropic.com/legal/aup)、[Claude Code 合规](https://code.claude.com/docs/en/legal-and-compliance)、[登录与第三方工具](https://support.claude.com/en/articles/13189465-log-in-to-your-claude-account)、[支持地区](https://www.anthropic.com/legal/supported-regions)、[安装](https://code.claude.com/docs/en/setup)、[认证](https://code.claude.com/docs/en/authentication)、[数据使用](https://code.claude.com/docs/en/data-usage)和 [CLI 参数](https://code.claude.com/docs/en/cli-reference)。
- 仅在本人确认实际使用地点和服务器所在地受支持后，通过独立维护流程安装并以普通账户核对版本。下载会向软件源暴露 VPS 出口。定位、网络诊断和出网地址配置各自独立。没有自动登录、代管订阅令牌、改写输入、发送项目内容、第三方模型中转或付费推理。不得用 IP 归属或 TLS 检测推断账号资格。
- 依据 [OpenSSH 公钥限制](https://man.openbsd.org/sshd.8)，诊断身份与普通工作账户分离，关闭终端与转发。用合成数据、离线自检和本机 SSH 回环验证。真实环境仍要验证服务器策略、限制和撤销。受限 CLI 参数本身无法证明终端安全，须独立执行[验证计划](validation.md)中的 G0 与适用的原版终端检查。认证、用途或数据流变化需重新评估。

2026-12-30 ｜ SSH 建连测试只向本人指定的单一服务器地址和端口发起 SSH 握手，在主机密钥回调处停止，不发送登录信息、不保存指纹。此步骤不涉及 Claude 认证、调用或数据处理。验证回环服务未收到用户认证，实际登录时另行核对控制台指纹。

2026-12-30 ｜ 本地地址配置与比对，不涉及新的 Claude 接入。保存本人指定的 SSH 入口、端口和预期出口，采用当前 Windows 用户 DPAPI，排除口令、账户、私钥和信任决定。原有定位与网络检测的接收方、触发条件及权限不变。将已获取的公网地址与预期值在本地比对，不能据此判断地区资格或账号可用性。通过合成数据验证结果一致、不符、未测、修改入口、保存并重新载入和清除。此前仅登录后能指定预期出口且重连会清空，容易把可登录的 IP 误认为实际出口。连接页分列输入，概览就地显示复核结果，保存需明确操作。

2026-12-30 ｜ 独立维护入口增加可选的 Google Chrome 稳定版。此项不接入 Claude，不更改 Claude 登录、模型请求、费用或项目数据流。只在本人明确选择 Chrome 时，使用 Ubuntu 依赖和 [Google Linux 软件源及签名密钥](https://www.google.com/linuxrepositories/) 下载稳定版，Google 和软件镜像可看到服务器出口，官方安装包可能配置更新源。与 [Google 安装说明](https://support.google.com/chrome/answer/95346?hl=en) 核对，按 Ubuntu amd64 测试，公开签名密钥仅用于验证软件包。不启动图形浏览器、关闭沙箱、建立远程桌面或读取浏览器用户数据。使用模拟测试和独立安装后的软件包与版本复查。配置页沿用逐项安装按钮和实际版本反馈，避免为安装浏览器触发其他产品的下载。

2026-12-30 ｜ 个人维护用 XFCE 远程桌面。用户明确授权在独立维护连接中按需安装 TigerVNC 和访问桌面，排除 Claude Code。核对 [个人条款](https://www.anthropic.com/legal/consumer-terms)、[使用政策](https://www.anthropic.com/legal/aup)、[Claude Code 合规](https://code.claude.com/docs/en/legal-and-compliance) 和 [支持地区](https://www.anthropic.com/legal/supported-regions)。此项不接入 Claude、不接收模型凭证或发送项目内容。查看器与本机普通状态密钥、未来的会话网关无关，不可作为日常会话通道使用。登录其他服务、交由他人使用或转接模型时须重新评估。

桌面仅由已登录的管理员在维护页手动打开，图形程序使用独立的 Linux 普通账户。该账户在桌面内拥有正常的图形程序和终端能力，因此不向普通连接或模型暴露。采用 [TigerVNC](https://tigervnc.org/doc/Xvnc.html) 的私有 Unix 套接字，RFB 经同一已认证 SSH 连接传输，不在两端增加监听的 TCP 端口。使用 [noVNC](https://novnc.com/noVNC/docs/API.html) 与 [WebView2](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/security) 在本机显示，禁用外部页面和文件传输。0.6.5 起可按下文限制共享纯文本。关闭时结束临时桌面，用户主目录中的文件和浏览器状态可能保留。通过离线查看器、链路和真实桌面启动、退出复查验证。成功条件是能操作已安装的 XFCE，明确显示连接状态及关闭时影响，避免新增公网服务和桌面口令。

2026-12-30 ｜ 管理员 SSH 密码记忆是本机凭据管理，不涉及 Claude 登录、令牌、会话或模型数据流，也不改变远端身份验证方式。维护窗口重开后需要反复输入密码。增加「仅本次」「记住密码」和单独忘记操作，使用 [Windows DPAPI 当前用户范围](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.dataprotectionscope)，按地址、端口、用户名和已核对的主机公钥隔离。只有选择记住并完成 SSH 认证才写入。验证单次连接不保存、保存后复用、认证失败不覆盖、目标变化拒绝和主动删除。不保存私钥口令，不从旧窗口、聊天或日志读取凭据。此功能不抵御以同一 Windows 身份运行的恶意程序。

2026-12-30 ｜ 普通账户权限复核。桌面启动时原有 sudo 判断未能确认无授权。仅调整本地维护脚本的固定语言环境和 [sudo 列表结果](https://manpages.ubuntu.com/manpages/noble/man8/sudo.8.html) 识别，权限不明时继续拒绝，无新增 Claude 接入。使用明确拒绝、授权和无法判断的模拟返回及实际桌面复查。不修改账户权限、sudoers 或远程 SSH 配置。

2026-12-30 ｜ 本人维护模式的后台验收。按 [sudo 1.9.15p5 的列表实现](https://github.com/sudo-project/sudo/blob/SUDO_1_9_15p5/plugins/sudoers/display.c#L485-L514) 校正管理员代查权限时的成功返回值。只有当前用户、主机与明确无授权的完整响应匹配才允许启动。验证空输出、错误、其他账户、混合授权和真实临时桌面启动及关闭。查看器自检不抢焦点。仅通过维护客户端原有桌面操作验证，无新增日常身份权限或 Claude 数据流。

2026-12-30 ｜ 独立维护桌面窗口的启动、失败反馈与本地版本辨识。不涉及 Claude 登录、调用、额度或项目内容，不改变维护授权、SSH 信任和普通账户权限。通过本地查看器和已授权的临时桌面验证提前退出、连接保持及主动关闭。后台只判断状态与画面尺寸，不保存画面，不发送键鼠或剪贴板数据。

2026-12-30 ｜ 本人独立维护连接。在 [个人条款](https://www.anthropic.com/legal/consumer-terms)、[使用政策](https://www.anthropic.com/legal/aup)、[Claude Code 合规](https://code.claude.com/docs/en/legal-and-compliance)、[本人登录](https://support.claude.com/en/articles/13189465-log-in-to-your-claude-account)、[地区](https://www.anthropic.com/supported-countries) 和 [安装文档](https://code.claude.com/docs/en/setup) 的现有边界内，桌面一键操作不安装、登录或调用 Claude，不触及模型输入、凭据或费用。完整环境按钮另有地区确认与原有 CLI 安装步骤。仅安装已选 Ubuntu 软件包和官方 Chrome，软件源可见出口。当前测试限桌面分支。

可恢复桌面仅为后续设计。当前版本只支持临时桌面，关闭时结束应用。将来如引入恢复功能，须重新验证管理身份、工作账户与设备范围，拒绝跨设备恢复或并发查看，独立测试结束、恢复和撤销。

2026-12-30 ｜ 普通工作账户的 Google Chrome 可单独添加标准桌面启动器，按实际桌面目录定位，拒绝覆盖已有不同文件。复核安装包、启动命令、图标和权限。此操作不启动浏览器，不读取浏览数据，不增加软件包或服务，不涉及 Claude 认证、模型调用或项目数据。

2026-12-30 ｜ 本人独立维护操作，仅补装 Ubuntu 的 fonts-noto-cjk。按 [Ubuntu 软件包管理](https://ubuntu.com/server/docs/how-to/software/package-management/) 核对目标和依赖，用普通账户的 [Fontconfig](https://manpages.ubuntu.com/manpages/noble/man1/fc-list.1.html) 对比中文、韩文和日文字形覆盖。仓库可见下载出口，不发送用户文字、浏览数据或项目资料。不改系统语言、输入法或运行中的桌面，不涉及 Claude 登录、调用、费用及数据处理。

2026-12-30 ｜ 个人维护桌面，按用户明确选择默认双向纯文本。已复核 [个人条款](https://www.anthropic.com/legal/consumer-terms)、[使用政策](https://www.anthropic.com/legal/aup)、[合规说明](https://code.claude.com/docs/en/legal-and-compliance)、[登录说明](https://support.claude.com/en/articles/13189465-log-in-to-your-claude-account) 和 [支持地区](https://www.anthropic.com/supported-countries)。功能不接入 Claude 或处理模型认证、计费及项目工具。只有用户在前台桌面按粘贴键时才向本人 VPS 发送本机文本，远程复制或剪切后允许一次回传。接收方为两端系统剪贴板和用户操作的程序，历史记录与保留受各端系统设置影响，避免复制敏感凭据。JustCode 只记共享方向，不记录文本。禁止后台同步、文件、图片及启动时自动回传。

参考 [TigerVNC 参数](https://manpages.ubuntu.com/manpages/noble/man1/Xtigervnc.1.html)、[noVNC API](https://novnc.com/noVNC/docs/API.html)、[WebView2 安全说明](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/security) 与 [Windows 剪贴板序号](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getclipboardsequencenumber)。只用原 SSH 图形通道，禁用 X11 选中即复制。前台切换方向时立即取消未完成的请求。合成文本验证两方向、用户触发、失焦、越界、中文和换行，再复查实际桌面连接。

2026-12-30 ｜ Chrome 网页语言偏好，仅限明确指定的独立维护任务。依照 [Linux 本机策略](https://support.google.com/chrome/a/answer/9027408)、[同步类别](https://chromeenterprise.google/policies/sync-types-list-disabled/) 与 [首选语言](https://chromeenterprise.google/policies/forced-languages/)，先隔离偏好设置的同步，再设置服务器首选语言，不修改工作机、账号资料或其他同步类别。核对本地策略冲突、策略文件重新加载和生效的语言顺序。不处理网站登录、令牌、历史或 Claude 数据。沿用已复核的个人使用和地区条件，不改变 Claude 认证、接入方式、计费或权限。

## 本次界面任务

首次维护时，用户要在一次确认前看清目标主机、工作账户和变更内容，执行后能区分已安装、工作机公钥已登记、独立连接已验证和可启动模型会话。单页保留逐项操作，避免多次填写管理员凭据。中断后先复查，不自动重放。日常检查不依赖管理员连接。

## 身份与数据范围

- 管理员只用于明确进入的部署和维护操作。切换到 Claude 页时，需确认断开管理连接。只读查询另建 SSH 连接，命令固定为 `justcode-status-v1`，返回协议版本、诊断身份、绑定的账户名和软件包版本。没有命令输入、通用终端、文件传输或反向工具权限。
- 工作账户默认 `justcode`。一键配置要求锁定口令、常规主目录、独立同名主组、无附加组、无现有授权公钥、无 sudo 授权。不会接管已有管理员，或给工作账户添加 SSH 登录密钥。对已有安装核对本工具管理的源配置、签名密钥指纹、包清单及普通账户下的 CLI 版本，这些检查无法证明旧系统的完整性。建议使用新的可信标准镜像。
- 本机按服务器地址、端口、工作账户区分密钥。使用 Windows 当前用户 DPAPI 加密 RSA-3072 私钥，仅将公钥用于登记。文件位于 `%LOCALAPPDATA%\JustCode\Devices`，文件名为摘要。地址别名或其他 Windows 用户会使用另一份密钥。此绑定不具备硬件证明能力。若密钥文件损坏，程序拒绝覆盖。不要复制用户配置、私钥或将其发给他人。
- 每把公钥对应独立的 `jcl_` 诊断身份。标准 Ubuntu OpenSSH 下，登录程序和公钥文件在管理员所有的 `/var/lib/justcode-links/<身份>/`，采用 `restrict` 和强制命令。只允许预定的无终端版本查询。若使用自定义 SSH 授权来源、登录限制或替代 SSH 服务，需在真实环境另行确认。程序不会放宽主机登录策略。
- 「撤销」只移除与本机公钥完全相符的受管授权文件。诊断账户、只读程序和本机密钥仍保留。若工作机丢失或本机密钥已损坏，需管理员通过服务商控制台核对并撤销相应授权。当前客户端尚无跨设备管理功能。

## 验收范围

工作机连接验证成功仅表明持有相应私钥的客户端能从已核对指纹的服务端取得当前版本。它不能证明账户已经登录、模型可用、整台服务器已加固、终端已隔离或工作机项目权限已开通。通过 [G0、V03 和 V04](validation.md) 前，「日常会话」页只提供只读检查。

本机单元测试使用模拟的系统账户、包管理器及文件权限。SSH 回环只解析固定请求、验证认证方式与响应。真实 Ubuntu 的软件源、PAM、OpenSSH 授权规则、注册和撤销仍需单独验收。
