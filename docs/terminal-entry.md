# 终端入口部署：先安全连上 Claude

**现在用管理员账户连接一次服务器就会自动完成授权，见[说明](workstation-access.md#管理员登录后自动授权这台电脑)。下文的手工步骤只在自动授权不可用时参考。**

**0.6.23：** 无需再选择本机项目。先核实服务器，再生成这台工作机的终端/工具公钥；面板“工作机范围”替代下文的“终端项目/项目标识”。新版使用独立密钥，旧项目授权不会自动扩展。启用工具回连时，终端强制入口的设备参数仍必须使用工具面板的“工具账户”。详见[迁移与当前边界](workstation-access.md)。下文保留独立维护步骤，不由客户端自动执行。

2026-12-31 ｜ 仅对话终端入口（独立维护说明）

目标：在 JustCode 日常页的终端窗口里，由本人操作自有开发机上的官方交互式 Claude Code。第一阶段只开终端、不接工作机工具回连（没有 `request_text` / `read_text`，也不需要反向端口转发）。后续启用工具回连另见[工具通道](tool-link.md)。

JustCode 只传终端字节和固定启动选项；不读取登录令牌，不调用模型 API，不代登录，不记录对话，不转发凭据，也不提供通用远端命令入口。连接本身不产生模型请求；对话、费用、用量和保留按本人在官方计划中的设置执行。入口只供同一账号持有人操作自己的开发机，不得提供给他人或用于规避服务限制。

2026-12-31｜仅对话终端入口部署说明｜本人通过 JustCode 操作自有开发机上的官方交互式 CLI｜依据：[个人条款](https://www.anthropic.com/legal/consumer-terms)、[使用政策](https://www.anthropic.com/legal/aup)、[Claude Code 合规说明](https://code.claude.com/docs/en/legal-and-compliance)、[登录说明](https://support.claude.com/en/articles/13189465-log-in-to-your-claude-account)、[支持地区](https://www.anthropic.com/legal/supported-regions)、[安装说明](https://code.claude.com/docs/en/setup)、[CLI 参考](https://code.claude.com/docs/en/cli-reference)、[权限模式](https://code.claude.com/docs/en/permission-modes)、[数据使用](https://code.claude.com/docs/en/data-usage)｜结论与限制：仅限本人在受支持地区使用本人官方账号的交互会话；不代登录、不接入 API、不转发令牌或原始对话。当前启动用 `--tools ""`、`--strict-mcp-config` 禁用 Claude Code 的内置工具并限制 MCP，不使用 `--restricted`；权限模式由会话选择（手动确认 default、计划模式 plan、全部允许 bypassPermissions）。服务器端不提供内置文件和命令工具；不传 `--mcp-config` 时仅对话。取消 `--restricted` 后可能加载服务器 CLI 账户的用户、项目、本地设置、hooks 与 plugins，服务器账户必须保持干净；不同版本的参数兼容性需实际核对，不能据此声称操作系统级隔离。未验证低版本兼容性，版本或参数不满足就不启用｜验证方法：按下方步骤核对版本、强制命令和权限；再用工作机 JustCode 实测画面、中文输入、缩放、会话生命周期与断线不重放，并在服务端核对进程和写入范围。完整原版终端验收（V01–V05、G0）仍待独立执行。

## 需要什么

- 自有 Ubuntu 22.04 或 24.04 LTS 开发机，标准 OpenSSH 服务。
- 一个已由独立维护流程创建的普通账户，默认 `justcode`：无 sudo、口令已锁定、没有其他可登录公钥、没有其他常规登录方式。JustCode 的“终端公钥”使用这个账户作为 SSH 登录名。
- 该账户下的官方 APT 稳定版 Claude Code。先确认可执行文件路径在 `/usr/bin/` 下（下文的 `/usr/bin/claude` 以实际输出为准），并且当前版本支持所用参数（`--tools`、`--strict-mcp-config`、`--permission-mode bypassPermissions`）。版本或参数不满足时先通过官方渠道更新；本说明不自动升级、不修改系统配置。
- 工作机 JustCode 已核对过服务器 SSH 主机指纹。`%LOCALAPPDATA%\JustCode\TerminalKeys` 中的私钥只留在 Windows，用当前用户 DPAPI 保护，不要复制或发送。

## 1. 在工作机准备终端公钥

1. 运行发布目录的 `JustCode.exe --tools`，进入日常页，填写已核对的服务器地址、端口和普通账户（如 `justcode`）。
2. 在页面下方选择本机项目，再点「终端公钥」。把显示的**普通账户、终端设备、终端项目、公钥**四项交给独立维护人员。
3. 本阶段不要点「连接工具通道」。

选本机项目只是为终端密钥和本机会话快捷方式确定隔离范围；本阶段不上传项目文件。

## 2. 在开发机以独立管理身份安装入口

以下命令都在开发机的**独立管理终端**中执行（服务商控制台或管理员自己的 SSH），不要通过日常终端按键输入。所有占位符由本人核对后替换。

先把仓库中的 `gateway/terminal.py` 用自己信任的方式复制到开发机临时位置，例如从工作机自己的终端执行 `scp gateway/terminal.py <管理员>@<服务器>:/tmp/justcode-terminal.py`。复制后核对两侧 SHA-256 一致（工作机 `Get-FileHash gateway/terminal.py -Algorithm SHA256`，开发机 `sha256sum /tmp/justcode-terminal.py`）。

确认 CLI 路径与版本：

```bash
sudo -iu justcode bash -lc 'command -v claude; claude --version'
```

输出应是指向官方软件包可执行文件的绝对路径（正常为 `/usr/bin/claude`），并能在实际版本中确认支持 `--tools`、`--strict-mcp-config` 与 `--permission-mode bypassPermissions`。任一项不符就停止，先由独立维护更新；下面以 `/usr/bin/claude` 为例。

把入口脚本安装为 root 只读文件：

```bash
sudo install -d -o root -g root -m 0755 /usr/local/lib/justcode
sudo install -o root -g root -m 0644 /tmp/justcode-terminal.py /usr/local/lib/justcode/terminal.py
sudo rm -f /tmp/justcode-terminal.py
sudo test -x /usr/bin/python3
sudo stat -c '%U:%G %a %n' /usr/local/lib/justcode/terminal.py
```

最后一行应为 `root:root 644`。该脚本只用 Python 标准库；不可让它对 `justcode` 可写。

## 3. 为强制入口登记终端公钥

先核对该普通账户没有其他可用的登录方式。口令应为锁定状态，且不能有 sudo 或其他常规登录密钥：

```bash
sudo passwd -S justcode
sudo -iu justcode bash -lc 'wc -l ~/.ssh/authorized_keys 2>/dev/null || true'
```

`passwd -S` 应显示 `L`（锁定）。如果账户有口令、sudo，或 `authorized_keys` 中已有其他公钥，先停止并改用/清理为专用普通账户；不要直接把终端公钥追加到还有其他登录方式的账户上。准备账户的专用目录和文件（已有文件不会被覆盖）：

```bash
sudo install -d -o justcode -g justcode -m 0700 /home/justcode/.ssh
sudo touch /home/justcode/.ssh/authorized_keys
sudo chown justcode:justcode /home/justcode/.ssh/authorized_keys
sudo chmod 0600 /home/justcode/.ssh/authorized_keys
```

把下面一行追加到 `/home/justcode/.ssh/authorized_keys`。用面板上的四项替换占位符，`/usr/bin/claude` 用第 2 步核实的绝对路径；整行必须保持在一行内。示例用 `sudo -u justcode tee -a` 追加，不会改动已有行：

```bash
sudo -u justcode tee -a /home/justcode/.ssh/authorized_keys >/dev/null <<'EOF'
restrict,command="/usr/bin/python3 -I -B /usr/local/lib/justcode/terminal.py 终端项目 终端设备 /usr/bin/claude" ssh-rsa 公钥
EOF
```

这里：

- `restrict` 禁止该公钥用于普通 Shell、SSH PTY、端口转发、Agent/X11 转发和用户启动脚本；客户端只发送固定命令 `justcode-terminal-v1`，真正的 PTY 由 `terminal.py` 在服务器侧创建。
- `command="..."` 由 sshd 强制执行。占位符 `终端项目`、`终端设备` 必须是面板上的十六进制值，且只在服务端配置里；普通账户名和 CLI 路径同样不由客户端传入。
- `terminal.py` 还会核对 `SSH_ORIGINAL_COMMAND` 必须等于 `justcode-terminal-v1`，并只接受固定的启动参数。不要为此放宽 `sshd_config`，本步骤不需要重启 SSH 服务。

核对属主和权限（`justcode` 家目录不能对组或其他用户可写）：

```bash
sudo stat -c '%U:%G %a %n' /home/justcode /home/justcode/.ssh /home/justcode/.ssh/authorized_keys
```

`.ssh` 应为 `justcode:justcode 700`，`authorized_keys` 应为 `justcode:justcode 600`；家目录应为 `justcode` 所有且非组/其他可写。若不满足，先由独立维护修正，不要继续。

## 4. 在工作机连接

1. 回到 `JustCode.exe --tools` 日常页，确认地址、端口、普通账户与上面一致；选择会话参数（模型、推理强度、权限模式）。权限模式只使用「手动确认」或「计划模式」。
2. 点「打开 Claude 终端」。首次使用「新开此会话」；只有之前由本终端创建过同一会话 ID 时，才点「恢复所选会话」。
3. 终端应显示官方 Claude Code 界面。若尚未登录，按终端里的官方提示由本人完成登录并核对账号、费用和地区；JustCode 只显示终端，不读取或保存登录状态。登录必须在官方 CLI 内完成，不要把令牌贴进聊天或本机配置。
4. 本阶段终端标题显示「仅对话」；不要连接工具通道。若看到未知选项、入口不匹配、权限错误或目标 CLI 不支持所选参数（例如 `bypassPermissions`），关闭终端并停止使用，先核对版本和服务端约束。

## 5. 最小验收

- 真实终端画面可见，中文输入正常，窗口缩放生效，`Ctrl+C` 可中断输出，关闭窗口后 SSH 会话结束；不自动重放输入。
- 服务端 `sudo pgrep -u justcode -af claude` 在新终端打开时能看到本次 CLI 进程，关闭窗口后消失（若网络中断后仍残留，由独立维护核查后再处理）。
- 在官方界面核对实际模型、版本和权限；通过只读提问确认模型没有可调用的命令/文件工具（本阶段 `--tools ""` 且没有 MCP 配置）。`--tools ""` 不是操作系统沙箱，也不限制账号持有人自己输入的命令。
- 退出并重新打开「恢复所选会话」，确认官方会话恢复行为以真实 CLI 为准；JustCode 的快捷方式只代表本机启动意图。
- 删除 `authorized_keys` 中该行后，新连接必须被拒绝；已经建立的会话不会因删除该行自动结束，先关闭终端窗口，必要时由管理员核对并结束残留进程。

## 6. 撤销与后续

- 撤销：关闭 JustCode 终端，再由管理员移除 `/home/justcode/.ssh/authorized_keys` 中这一行；如需立即停止残留进程，由管理员核对后处理。不要删除或改写无关账户的密钥。
- 后续要让 Claude 通过 MCP 请求工作机文本片段，需要另开工具身份、反向端口转发和 `/etc/justcode/<工具账户>.json`，按[工具通道](tool-link.md)单独配置和验收。启用工具时，本入口强制命令中的设备参数应改为面板「工具账户」显示的 `jct_...`，不要沿用本阶段“终端设备”的值。当前工具仍只有逐次预览批准的只读文本读取；编辑、构建和任务能力尚未实现。
