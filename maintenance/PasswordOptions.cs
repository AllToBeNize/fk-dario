using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace JustCode;

public partial class MainWindow
{
    private readonly AdminPasswords passwords = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JustCode", "AdminPasswords"), KnownHosts);
    private bool storedLogin;
    private bool rejectedSavedLogin;

    private void AdminChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized) return;
        Secret.Clear();
        RefreshLogin();
    }

    private void RefreshLogin(bool preserveChoice = false)
    {
        bool key = KeyMode.IsChecked == true;
        PasswordOptions.Visibility = key ? Visibility.Collapsed : Visibility.Visible;
        KeyHint.Visibility = key ? Visibility.Visible : Visibility.Collapsed;
        storedLogin = false;
        if (!key)
        {
            try
            {
                var (host, port) = ReadEndpoint();
                storedLogin = passwords.Exists(host, port, Admin.Text.Trim());
            }
            catch (SetupException) { }
        }
        if (!preserveChoice)
        {
            rejectedSavedLogin = false;
            if (storedLogin) RememberPassword.IsChecked = true;
            else OnceOnly.IsChecked = true;
        }
        ForgetPassword.Visibility = storedLogin ? Visibility.Visible : Visibility.Collapsed;
        DescribePassword();
    }

    private void DescribePassword()
    {
        if (KeyMode.IsChecked == true) return;
        bool remember = RememberPassword.IsChecked == true;
        using var current = Secret.SecurePassword;
        bool replacing = current.Length > 0;
        PasswordHint.Foreground = Muted;
        SecretLabel.Text = "登录密码";
        if (remember && storedLogin && !replacing && !rejectedSavedLogin)
        {
            SecretLabel.Text = "登录密码（已保存，可留空）";
            PasswordHint.Text = "可直接连接。输入新密码并成功登录后将更新记录。";
            PasswordHint.Foreground = Green;
        }
        else if (remember)
        {
            PasswordHint.Text = rejectedSavedLogin && !replacing ? "请重新输入有效密码。" :
                "成功登录后用当前 Windows 账户加密保存。请仅在私人电脑上使用。";
        }
        else PasswordHint.Text = storedLogin ? "本次请手动输入，原有记录不变。" : "本次登录不会保存密码。使用 root 或免密 sudo 账户。";
    }

    private void RememberChanged(object sender, RoutedEventArgs e)
    {
        if (IsInitialized) DescribePassword();
    }

    private void PasswordEdited(object sender, RoutedEventArgs e)
    {
        if (IsInitialized) DescribePassword();
    }

    private void ForgetLoginPassword(object sender, RoutedEventArgs e)
    {
        if (busy || session != null || !storedLogin) return;
        try
        {
            var (host, port) = ReadEndpoint();
            passwords.Forget(host, port, Admin.Text.Trim());
            Secret.Clear();
            RefreshLogin();
            State.Foreground = Muted;
            State.Text = "已忘记此账户的本机密码记录。服务器密码与主机指纹未更改。";
        }
        catch
        {
            State.Foreground = Red;
            State.Text = "无法删除本机密码记录，请检查文件权限。";
        }
    }

    private void ShowLoginResult(Login login, VpsSession active)
    {
        string? notice = null;
        bool warning = active.SaveFailed;
        if (active.SaveFailed) notice = "SSH 已登录，但密码保存失败。请检查本机存储权限。";
        else if (active.SavedPassword || active.UsedSavedPassword)
        {
            notice = active.SavedPassword ? "密码已在本机加密保存。" : "已使用本机保存的密码登录。";
            try
            {
                if (File.Exists(AddressProfile.Location))
                {
                    var saved = AddressProfile.Load(AddressProfile.Location);
                    if (string.Equals(saved.Host, login.Host, StringComparison.OrdinalIgnoreCase) &&
                        saved.Port == login.Port && saved.Admin != login.User)
                        (saved with { Admin = login.User }).Save(AddressProfile.Location);
                }
            }
            catch
            {
                warning = true;
                notice += "未更新地址记录中的管理员用户名。";
            }
        }
        if (notice == null) return;
        Report(notice);
        State.Foreground = warning ? Amber : Green;
    }
}
