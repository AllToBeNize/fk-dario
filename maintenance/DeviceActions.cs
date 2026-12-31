using System.Windows;
using System.Windows.Controls;

namespace JustCode;

public partial class MainWindow
{
    private void ResetLink()
    {
        LinkState.Text = "本机尚未验证  ·  只允许查询版本";
        LinkState.Foreground = Muted;
        DayResult.Text = "尚未验证";
        DayResult.Foreground = Muted;
        DailyRoute.Text = "验证时自动比较直连和系统代理。代理可见 SSH 入口与端口。";
    }

    private void RefreshActions()
    {
        var user = User.Text.Trim();
        bool same = user == Value(actual, "user");
        bool ordinary = same && Value(actual, "account") is "missing" or "present" &&
                        user != Admin.Text.Trim() && !user.StartsWith("jcl_", StringComparison.Ordinal);
        QuickSetup.IsEnabled = permitted && ordinary && !needsCheck && !Flag(actual, "otherClaude");
        QuickSetup.ToolTip = !permitted ? "需要 root 或免密 sudo 管理账户" :
            needsCheck || !same ? "请先重新检测" : !ordinary ? "请选择独立的普通工作账户" :
            Flag(actual,"otherClaude") ? "请先核对已有的 Claude 安装" : "安装缺失项并复查通道";
        ToolTipService.SetShowOnDisabled(QuickSetup, true);
        Register.IsEnabled = QuickSetup.IsEnabled && Value(actual, "account") == "present" && Value(actual, "claude") != "";
        EntryUpdate.IsEnabled = permitted && !needsCheck;
        VerifyDevice.IsEnabled = same && !needsCheck;
        Revoke.IsEnabled = same && permitted && !needsCheck;
    }

    private void DailyEdited(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized || busy) return;
        HidePublicKey();
        BindShortcuts();
        DailyRoute.Text = "验证时自动比较直连和系统代理。代理可见 SSH 入口与端口。";
        DayResult.Text = "尚未验证";
        DayResult.Foreground = Muted;
        if (DailyTab.IsChecked != true) return;
        State.Text = "使用登记时的 SSH 入口和工作账户。";
        State.Foreground = Muted;
    }

    private async Task CheckDaily()
    {
        string host = DayHost.Text.Trim().Trim('[', ']');
        string user = DayUser.Text.Trim();
        int.TryParse(DayPort.Text, out int port);
        SetBusy(true, "正在核对服务器指纹和工作机密钥…");
        DailyRoute.Text = "正在核对本机密钥并测速…";
        DayResult.Text = "验证中…";
        DayResult.Foreground = Muted;
        try
        {
            using var key = await Task.Run(() => Workstation.Open(host, port, user, false));
            var route = await PathChoice.Measure(host, port);
            DailyRoute.Text = route.Comparison;
            string package = await Task.Run(() => key.Check(KnownHosts, route: route));
            DayResult.Foreground = Green;
            DayResult.Text = $"只读通道已验证  ·  {user}  ·  Claude Code {package}  ·  {DateTime.Now:HH:mm:ss}";
            State.Text = "版本查询完成，已断开只读连接。工具回连需独立验证。";
        }
        catch (Exception ex)
        {
            DailyRoute.Text = "验证未完成。请检查工作机密钥和 SSH 入口。";
            DayResult.Text = ex is SetupException ? ex.Message : "无法核实工作机身份。";
            State.Text = "只读验证失败，未尝试管理员登录。";
            DayResult.Foreground = State.Foreground = Red;
        }
        finally { SetBusy(false); }
    }

    private bool ConfirmAction(string action, string host, int port, string user)
    {
        if (action == "verify") return true;
        string summary = $"SSH 入口   {host}  /  {port}\n工作账户   {user}\n\n";
        summary += action == "revoke"
            ? "仅撤销此地址和账户对应的工作机公钥。不会删除工作账户、软件、本机密钥或终止现有连接。是否继续？"
            : (action == "install"
                ? "创建或复核独立普通账户。按需添加官方 APT 软件源、安装依赖和 Claude Code 稳定版，并复查版本。\n"
                : "核对已有独立账户和 Claude Code 版本。\n") +
              "在本机生成或复用专用密钥，在 VPS 创建或复用独立诊断账户并登记公钥，仅用于查询版本。\n" +
              "随后授权这台电脑使用会话和本机工具，各用一把只能运行固定程序的公钥。\n\n" +
              "不修改 SSH 服务、网络、时区或语言，不登录 Claude。中断后已完成的操作会保留。\n\n" +
              "已确认本人使用地点和服务器所在地均在 Anthropic 支持地区，继续操作吗？";
        return Floating.Ask(this, summary, action switch
        {
            "install" => "确认一键配置",
            "attach" => "登记工作机",
            _ => "撤销本机公钥"
        }, "继续");
    }

    private async void DeviceAction(object sender, RoutedEventArgs e)
    {
        if (busy || needsCheck || session is not { } ssh ||
            sender is not Button { Tag: string action, IsEnabled: true } ||
            action is not ("install" or "attach" or "verify" or "revoke") || (!permitted && action != "verify")) return;
        bool sent = false, acknowledged = false;
        try
        {
            var host = Host.Text.Trim().Trim('[', ']');
            int port = int.Parse(Port.Text.Trim());
            string user = SelectedUser();
            if (Value(actual, "user") != user || !ConfirmAction(action, host, port, user)) return;
            ResetLink();
            SetBusy(true, "正在读取本机专用密钥…");
            LinkState.Text = "处理中…";
            using var key = await Task.Run(() => Workstation.Open(host, port, user, action is "install" or "attach"));
            string package = Value(actual, "claude");
            if (action != "verify")
            {
                sent = true;
                Stage("维护中", Amber);
                var receipt = await Task.Run(() => ssh.Foundation(key.Request(action), Report));
                package = key.Validate(receipt, action);
                acknowledged = true;
                if (action == "revoke")
                {
                    Stage("已检测", Green);
                    LinkState.Text = "本机公钥已移除  ·  现有连接不会中断";
                    Report("已核实受管授权文件中没有本机公钥。");
                    return;
                }
                Report("已核对普通账户与 CLI，公钥已登记。正在重新读取系统状态…");
                await InspectAgain();
                if (Value(actual, "account") != "present" || Value(actual, "claude") != package)
                    throw new SetupException("工作账户或软件包复查不符，请检查服务器。");
            }
            LinkState.Text = "正在通过本机密钥独立验证…";
            var verified = await Task.Run(() => key.Check(KnownHosts, package == "" ? null : package, ssh.Route));
            LinkState.Foreground = Green;
            LinkState.Text = $"只读验证通过  ·  Claude Code {verified}  ·  {DateTime.Now:HH:mm:ss}";
            Report($"已用本机密钥独立查询到 Claude Code {verified}。");
            State.Foreground = Green;
            if (action != "verify") await LetIn(ssh);
        }
        catch (Exception ex)
        {
            string reason = ex is SetupException ? ex.Message : "连接中断或回执不完整，请重新核对状态。";
            if (sent)
            {
                try { await InspectAgain(); }
                catch { Unconfirmed("复查失败，请重新连接。"); }
            }
            string status = acknowledged && action != "revoke" ? "已登记，验证未通过" :
                sent ? "操作未确认" : "未验证";
            LinkState.Text = status + "  ·  " + reason;
            LinkState.Foreground = Red;
            Report(status + "。 " + reason + (needsCheck ? " 请重新连接复查。" : ""));
            State.Foreground = Red;
        }
        finally { SetBusy(false); }
    }
}
