using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace JustCode;

// The address pair is a local preference. It never grants SSH trust or modifies routing.
internal sealed record AddressProfile(string Host, int Port, string ExpectedExit, string? Admin = null,
    bool? Locate = null)
{
    internal static string Location => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JustCode", "VpsAddresses.dpapi");

    internal void Save(string path)
    {
        byte[] raw = JsonSerializer.SerializeToUtf8Bytes(this);
        var bytes = ProtectedData.Protect(raw, null, DataProtectionScope.CurrentUser);
        string folder = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(folder);
        string temp = Path.Combine(folder, Path.GetRandomFileName());
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                output.Write(bytes);
            File.Move(temp, path, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal static void Forget(string path) => File.Delete(path);

    internal static AddressProfile Load(string path)
    {
        var raw = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
        if (JsonSerializer.Deserialize<AddressProfile>(raw) is not { } value ||
            value.Host is not { Length: > 0 and <= 253 } || Uri.CheckHostName(value.Host) == UriHostNameType.Unknown ||
            value.Port is < 1 or > 65535 || value.ExpectedExit is not { Length: <= 45 })
            throw new InvalidDataException();
        return value;
    }
}

public partial class MainWindow
{
    private void AddressEdited()
    {
        SaveAddresses.IsEnabled = true;
        AddressNote.Text = "登录后核对出口，不改路由。只在本机加密保存地址和端口。";
        AddressNote.Foreground = Muted;
    }

    private void ExitEdited(object sender, TextChangedEventArgs e)
    {
        if (IsInitialized) AddressEdited();
    }

    private void ShowSaved()
    {
        ForgetAddress.Visibility = Visibility.Visible;
        SaveAddresses.IsEnabled = false;
        AddressNote.Text = "地址已加密保存在本机。登录后核对出口，不改路由。";
        AddressNote.Foreground = Green;
    }

    internal bool LoadProfile()
    {
        if (!File.Exists(AddressProfile.Location)) return false;
        ForgetAddress.Visibility = Visibility.Visible;
        try
        {
            var value = AddressProfile.Load(AddressProfile.Location);
            _ = ExpectedIp(value.ExpectedExit);
            Host.Text = DayHost.Text = value.Host;
            Port.Text = DayPort.Text = value.Port.ToString();
            if (value.Admin is { Length: > 0 and <= 32 }) Admin.Text = value.Admin;
            InitialExit.Text = value.ExpectedExit;
            if (value.Locate == false) Manual.IsChecked = true;
            RefreshLogin();
            ShowSaved();
            // An address alone must never select the default administrator for login.
            return storedLogin && value.Admin == Admin.Text && RememberPassword.IsChecked == true;
        }
        catch
        {
            AddressNote.Text = "无法读取本机地址记录，请核对 Windows 用户或忘记地址后重新填写。";
            AddressNote.Foreground = Amber;
            return false;
        }
    }

    // Daily startup keeps the administrator signed out until the settings page is opened, then uses the saved
    // login by itself. One attempt per launch, so a changed password is never retried in a loop.
    internal void SignInOnSettings()
    {
        bool tried = false;
        ConfigTab.Checked += (_, _) => Dispatcher.BeginInvoke(async () =>
        {
            if (tried || busy || session != null || ConfigTab.IsChecked != true) return;
            tried = true;
            await ConnectAtStartup();
        });
    }

    private void SaveProfile(object sender, RoutedEventArgs e)
    {
        if (busy || session != null) return;
        try
        {
            var (host, port) = ReadEndpoint();
            var profile = new AddressProfile(host, port, ExpectedIp(InitialExit.Text)?.ToString() ?? "",
                storedLogin && RememberPassword.IsChecked == true ? Admin.Text.Trim() : null, Geo.IsChecked == true);
            profile.Save(AddressProfile.Location);
            if (profile != AddressProfile.Load(AddressProfile.Location)) throw new InvalidDataException();
            if (toolStop == null && workspace == null && DayHost.Text.Length == 0)
            {
                DayHost.Text = host;
                DayPort.Text = port.ToString();
            }
            ShowSaved();
        }
        catch (Exception ex)
        {
            AddressNote.Text = ex is SetupException ? ex.Message : "无法保存地址。请检查本机用户和文件权限。";
            AddressNote.Foreground = Red;
        }
    }

    private void ForgetProfile(object sender, RoutedEventArgs e)
    {
        if (busy || session != null) return;
        try
        {
            AddressProfile.Forget(AddressProfile.Location);
            ForgetAddress.Visibility = Visibility.Collapsed;
            Host.Clear();
            Port.Text = "22";
            if (toolStop == null && workspace == null)
            {
                DayPort.Text = "22";
                DayHost.Clear();
            }
            InitialExit.Clear();
            AddressEdited();
            AddressNote.Text = "已忘记地址。独立保存的密码、指纹和密钥仍保留。";
        }
        catch
        {
            AddressNote.Text = "无法移除本机地址记录。请检查文件权限。";
            AddressNote.Foreground = Red;
        }
    }
}
