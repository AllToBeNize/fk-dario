using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;

namespace JustCode;

internal sealed partial class VpsSession
{
    // SHA-256 of entries released before the status line existed. Anything else was changed by hand and is left alone.
    private static readonly string[] KnownEntries =
        ["7c05208d40329b7348e450cf2260911bf67f6bb7479332e2d6ad998e7f69fe97",
         "a57ede6c824d74999e7acd98afd802979e59188d4a2ceea8ddee740ae42d3b4d",
         // With the status line, before the conversation view.
         "1da82dd771f374ab7291800fc11393584ac4c1c6d247e8928d8e530a231c38f8",
         // With the conversation view, before the question dialog.
         "91d5fe3afcadbe00b67536a6092c8694174cf4041fa6c4bbb942a509fe6c14d8",
         // With the question tool, before answers from this window.
         "57e902dcf81af78ddf54d936f32b95ef2545f78d7ecad43ea55a9b8e80269b23",
         // With answers from this window, before conversations kept running without it.
         "9b557ddd81c7bcb845f2883f64553cf2feba5cee6f4121ca910e88d0eb977a09",
         // With lasting conversations, before the suggestions were switched on for certain.
         "dc1c2852773f2d407d5bfd6bd1b5d388c5797265916a38f519a8ca25db00ec7b",
         // Before a conversation could be deleted.
         "dd3f036743ef58698d4b7494c3a49d4656a8e0ca35a06065c1666580685998f6",
         // Before rules and the list of skills.
         "1e1c901b87a9faa21c670b9bf785d5eef1358ca8fb4e26112ddea398838039a6",
         // Before rules were files on the server.
         "6d36f4f5ef0dc09a238c30f9ec5c8d8aa1e40708ced4255c53f629f028a014aa"];
    // The tool adapter before it could reconnect, with either kind of line ending.
    private static readonly string[] KnownAdapters =
        ["168c3f3e51b991e3f64b1e0fca937822aa15177f208f08ce7887c4fe7a2fa262", "4487eb3bc77c36a5767fc216d67e985a1022a13c6512aab3533e7f6c821e5248"];

    // Whether the tool adapter on the server was brought up to date as well.
    internal bool AdapterKept { get; private set; }

    private static string EntryAsset(string name)
    {
        using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
            ?? throw new SetupException("程序缺少会话入口文件，请重新构建。");
        using var reader = new StreamReader(resource, new UTF8Encoding(false, true));
        return reader.ReadToEnd().Replace("\r\n", "\n");
    }

    internal static (string Command, string Input) EntryRequest(bool install)
    {
        string script = Convert.ToBase64String(Encoding.UTF8.GetBytes(EntryAsset("entry.py")));
        string run = "/usr/bin/python3 -I -B -c 'import base64;exec(base64.b64decode(\"" + script + "\"))'";
        string input = JsonSerializer.Serialize(new
        {
            action = install ? "install" : "check",
            files = new Dictionary<string, string>
            {
                ["status.py"] = EntryAsset("gateway/status.py"), ["chat.py"] = EntryAsset("gateway/chat.py"), ["ask.py"] = EntryAsset("gateway/ask.py"),
                ["terminal.py"] = EntryAsset("gateway/terminal.py")
            },
            known = KnownEntries,
            link = new { text = EntryAsset("gateway/link.py"), known = KnownAdapters }
        });
        return ("if [ \"$(id -u)\" = 0 ]; then exec " + run + "; else exec sudo -n " + run + "; fi", input);
    }

    // Uses the authenticated management connection only. The daily identity has no such command.
    internal async Task<string> UpdateEntryAsync(bool install)
    {
        var (text, request) = EntryRequest(install);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        using var command = client.CreateCommand(text);
        var execution = command.ExecuteAsync(limit.Token);
        using (var input = command.CreateInputStream())
        {
            await input.WriteAsync(Encoding.UTF8.GetBytes(request + "\n"), limit.Token).ConfigureAwait(false);
            await input.FlushAsync(limit.Token).ConfigureAwait(false);
        }
        await execution.WaitAsync(limit.Token).ConfigureAwait(false);
        AdapterKept = !command.Result.Contains("\"tools\": \"current\"");
        return EntryResult(command.Result);
    }

    internal static string EntryResult(string output)
    {
        string state = "", reason = "";
        try
        {
            using var data = JsonDocument.Parse(output);
            state = data.RootElement.GetProperty("state").GetString() ?? "";
            if (data.RootElement.TryGetProperty("reason", out var why)) reason = why.GetString() ?? "";
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { }
        if (state is "current" or "outdated" or "installed") return state;
        throw new SetupException(reason switch
        {
            "missing" => "服务器上没有找到会话入口，请先按终端入口文档部署。",
            "changed" => "服务器上的会话入口被改过，为避免覆盖没有更新。",
            "ownership" => "会话入口的所有者或权限不符合要求，没有更新。",
            "probe" => "状态脚本在服务器上试运行失败，已还原。",
            "" => "服务器没有返回有效结果，请重新检查。",
            _ => "更新失败，请重新检查会话入口。"
        });
    }
}

public partial class MainWindow
{
    private async void UpdateEntry(object sender, RoutedEventArgs e)
    {
        if (!busy && session is { } ssh && permitted) await UpdateEntry(ssh);
    }

    // Offered in a conversation whose server entry is older than this client.
    private bool refreshed;

    // Brings the server's own JustCode programs up to this client's version, once per start and without asking.
    private async void RefreshServer()
    {
        if (refreshed) return;
        refreshed = true;
        try
        {
            for (int i = 0; (busy || startingSession) && i < 240 && !leaving; i++) await Task.Delay(500);
            if (leaving) return;
            if (busy || startingSession) { refreshed = false; return; }
            EntryState.Foreground = Muted;
            await Upgrade(null, true);
        }
        catch { EntryState.Foreground = Red; }
        ChatLink.Stale = false;
        if (EntryState.Foreground == Green) return;
        // From here on the button in the conversation offers it.
        ChatLink.Manual = joinSoon = true;
        foreach (var live in lives) live.Pane?.ReportOld(true);
    }

    private async void UpgradeRequested(TerminalPane? pane)
    {
        await Upgrade(pane, false);
        if (EntryState.Foreground == Green) ChatLink.Manual = false;
    }

    private async Task Upgrade(TerminalPane? pane, bool quiet)
    {
        void Tell(string text) { if (quiet) return; if (pane != null) pane.Tell(text); else TellHome(text); }
        if (busy) { Tell("正在执行其他任务，请稍后再试。"); return; }
        if ((permitted ? session : null) is not { } ssh)
        {
            // The login saved on this PC, only for this fixed update.
            Tell("正在连接服务器…");
            try { ssh = await ConnectSaved(CancellationToken.None); }
            catch (Exception ex) { Tell((ex is SetupException ? ex.Message : "没有连上服务器。") + "可以先在设置页连接服务器，再点这里更新。"); return; }
            try { await UpdateEntry(ssh); }
            finally { await Task.Run(ssh.Dispose); }
        }
        else await UpdateEntry(ssh);
        Tell(EntryState.Foreground == Red ? EntryState.Text : "");
    }

    private async Task UpdateEntry(VpsSession ssh)
    {
        try
        {
            SetBusy(true, "正在检查服务器会话入口…");
            string state = await Task.Run(() => ssh.UpdateEntryAsync(false));
            if (state == "outdated")
            {
                // The click was the decision; the button says what it does.
                State.Text = "正在更新并验证…";
                state = await Task.Run(() => ssh.UpdateEntryAsync(true));
            }
            EntryState.Text = $"已启用 · {DateTime.Now:HH:mm:ss} 核实";
            foreach (var live in lives) live.Pane?.RetryChat();
            joinSoon = true;
            if (state == "installed") RestartLoad();
            else monitorSoon = true;
            EntryState.Foreground = State.Foreground = Green;
            State.Text = (state == "installed" ? "会话入口已更新，原文件已备份。" : "会话入口已是最新。") +
                (ssh.AdapterKept ? "工具通道程序与预期不符，没有改动：对话仍会继续运行，但重新接回后要停止再打开一次，才能使用本机工具。" : "");
            Report(State.Text);
        }
        catch (Exception ex)
        {
            EntryState.Text = ex is SetupException ? ex.Message : "连接中断，结果未知。请重新点击检查。";
            EntryState.Foreground = State.Foreground = Red;
            State.Text = EntryState.Text;
        }
        finally { SetBusy(false); }
    }
}
